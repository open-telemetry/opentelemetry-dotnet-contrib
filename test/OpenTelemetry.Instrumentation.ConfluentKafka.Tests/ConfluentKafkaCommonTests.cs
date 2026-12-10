// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Instrumentation.ConfluentKafka.Tests;

public class ConfluentKafkaCommonTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("message-key", "message-key")]
    [InlineData(42, "42")]
    [InlineData(true, "True")]
    public void FormatMessageKey_ReturnsCanonicalValue(object key, string expected)
    {
        var actual = ConfluentKafkaCommon.FormatMessageKey(key);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FormatMessageKey_UsesRoundTripDateTimeFormat()
    {
        var key = new DateTime(2026, 7, 7, 12, 34, 56, 789, DateTimeKind.Utc).AddTicks(1234);

        var actual = ConfluentKafkaCommon.FormatMessageKey(key);

        Assert.Equal("2026-07-07T12:34:56.7891234Z", actual);
    }

    [Fact]
    public void FormatMessageKey_OmitsKeyWithoutCanonicalFormat()
    {
        var actual = ConfluentKafkaCommon.FormatMessageKey(new DisplayOnlyKey());

        Assert.Null(actual);
    }

    [Fact]
    public void FormatMessageKey_DoesNotTruncateKeyAtMaximumLength()
    {
        var key = new string('a', ConfluentKafkaCommon.MaxMessageKeyLength);

        var actual = ConfluentKafkaCommon.FormatMessageKey(key);

        Assert.Same(key, actual);
    }

    [Fact]
    public void FormatMessageKey_TruncatesLongStringKey()
    {
        var key = new string('a', 900_000);

        var actual = ConfluentKafkaCommon.FormatMessageKey(key);

        Assert.Equal(new string('a', ConfluentKafkaCommon.MaxMessageKeyLength), actual);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(ConfluentKafkaCommon.MaxTopicNameLength, false)]
    [InlineData(ConfluentKafkaCommon.MaxTopicNameLength + 1, true)]
    [InlineData(900_000, true)]
    public void IsTopicNameTooLong_ReturnsExpectedValue(int? length, bool expected)
    {
        var topic = length is { } value ? new string('a', value) : null;

        var actual = ConfluentKafkaCommon.IsTopicNameTooLong(topic);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("lkc-abc123")]
    [InlineData("5L6g3nShT-eMCtK--X86sw")]
    public void ValidateClusterId_ReturnsClusterId(string? clusterId)
    {
        var actual = ConfluentKafkaCommon.ValidateClusterId(clusterId);

        Assert.Same(clusterId, actual);
    }

    [Fact]
    public void ValidateClusterId_ReturnsClusterIdAtMaximumLength()
    {
        var clusterId = new string('a', ConfluentKafkaCommon.MaxClusterIdLength);

        var actual = ConfluentKafkaCommon.ValidateClusterId(clusterId);

        Assert.Same(clusterId, actual);
    }

    [Theory]
    [InlineData(ConfluentKafkaCommon.MaxClusterIdLength + 1)]
    [InlineData(1_000_000)]
    public void ValidateClusterId_IgnoresOverLongClusterId(int length)
    {
        var actual = ConfluentKafkaCommon.ValidateClusterId(new string('a', length));

        Assert.Null(actual);
    }

    [Fact]
    public void FormatMessageKey_DoesNotSplitSurrogatePairWhenTruncating()
    {
        // The emoji (a surrogate pair) straddles the maximum length.
        var key = new string('a', ConfluentKafkaCommon.MaxMessageKeyLength - 1) + "\U0001F600" + new string('b', 10);

        var actual = ConfluentKafkaCommon.FormatMessageKey(key);

        Assert.Equal(new string('a', ConfluentKafkaCommon.MaxMessageKeyLength - 1), actual);
    }

    private sealed class DisplayOnlyKey : IFormattable
    {
        public string ToString(string? format, IFormatProvider? formatProvider) => "display-value";
    }
}
