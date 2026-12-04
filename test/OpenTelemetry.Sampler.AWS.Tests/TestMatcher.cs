// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;

namespace OpenTelemetry.Sampler.AWS.Tests;

public class TestMatcher
{
    [Theory]
    [InlineData(null, "*")]
    [InlineData("", "*")]
    [InlineData("HelloWorld", "*")]
    [InlineData("HelloWorld", "HelloWorld")]
    [InlineData("HelloWorld", "Hello*")]
    [InlineData("HelloWorld", "*World")]
    [InlineData("HelloWorld", "?ello*")]
    [InlineData("HelloWorld", "Hell?W*d")]
    [InlineData("Hello.World", "*.World")]
    [InlineData("Bye.World", "*.World")]
    [InlineData("HELLOWORLD", "HelloWorld")]
    [InlineData("HelloWorld", "HelloWorld*")]
    [InlineData("HelloWorld", "*HelloWorld*")]
    [InlineData("HelloWorld", "H*o*o*d")]
    [InlineData("HelloWorld", "??????????")]
    [InlineData("Hello\nWorld", "Hello?World")]
    [InlineData("Hello\nWorld", "Hello*")]
    [InlineData("/health", "/health*")]
    [InlineData("/health/ready", "/health*")]
    [InlineData("HelloWorld", "*d")]
    [InlineData("HelloWorld", "*?d")]
    [InlineData("HelloWorld", "*o?l?")]
    [InlineData("HelloWorld", "H*o*o?ld")]
    [InlineData("HelloWorld", "*HelloWorld")]
    [InlineData("HelloWorld", "Hello*World")]
    [InlineData("aaaa", "*aaaa")]
    [InlineData("abab", "*ab*ab")]
    public void TestWildcardMatch(string? input, string pattern)
    {
        Assert.True(Matcher.WildcardMatch(input, pattern));
    }

    [Theory]
    [InlineData(null, "Hello*")]
    [InlineData("HelloWorld", null)]
    [InlineData("", "?")]
    [InlineData("HelloWorld", "Hello")]
    [InlineData("helloworld", "Hello*")]
    [InlineData("HelloWorld", "?????????")]
    [InlineData("HelloWorld", "???????????")]
    [InlineData("HelloWorld", "*Hello")]
    [InlineData("HelloWorld", "World*")]
    [InlineData("HelloWorld", "?ello")]
    [InlineData("HelloWorld", "H*o*o*x")]
    [InlineData("/api/users/health/orders", "/health*")]
    [InlineData("/api/insurance/health-plans", "/health*")]
    [InlineData("/checkout", "?")]
    [InlineData("HelloWorld", "*x")]
    [InlineData("HelloWorld", "*?x")]
    [InlineData("HelloWorld", "*HelloWorldd")]
    [InlineData("HelloWorld", "Hello*Worldd")]
    [InlineData("HelloWorld", "Hello*lWorld")]
    [InlineData("aaa", "*aaaa")]
    [InlineData("abab", "*abc*ab")]
    [InlineData("ab", "ab*b")]
    public void TestWildcardDoesNotMatch(string? input, string? pattern)
    {
        Assert.False(Matcher.WildcardMatch(input, pattern));
    }

    [Fact]
    public void TestAttributeMatching()
    {
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("dog", "bark"),
            new("cat", "meow"),
            new("cow", "mooo"),
        };

        var ruleAttributes = new Dictionary<string, string>
        {
            { "dog", "bar?" },
            { "cow", "mooo" },
        };

        Assert.True(Matcher.AttributeMatch(tags, ruleAttributes));
    }

    [Fact]
    public void TestAttributeMatchingWithoutRuleAttributes()
    {
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("dog", "bark"),
            new("cat", "meow"),
            new("cow", "mooo"),
        };

        var ruleAttributes = new Dictionary<string, string>();

        Assert.True(Matcher.AttributeMatch(tags, ruleAttributes));
    }

    [Fact]
    public void TestAttributeMatchingWithNullRuleAttributes()
    {
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("dog", "bark"),
        };

        Assert.True(Matcher.AttributeMatch(tags, null));
    }

    [Fact]
    public void TestAttributeMatchingDoesNotCountARepeatedTagKeyMoreThanOnce()
    {
        // The rule needs both attributes, but only one of them is present, even though it is present twice.
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("dog", "bark"),
            new("dog", "woof"),
        };

        var ruleAttributes = new Dictionary<string, string>
        {
            { "dog", "*" },
            { "cow", "*" },
        };

        Assert.False(Matcher.AttributeMatch(tags, ruleAttributes));
    }

    [Fact]
    public void TestAttributeMatchingWithRepeatedTagKeysThatMatchEveryRuleAttribute()
    {
        // Each attribute of the rule is matched, which is not changed by the tag which matches one of them being repeated.
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("dog", "bark"),
            new("dog", "bark"),
            new("cat", "meow"),
            new("cow", "mooo"),
            new("cow", "mooo"),
            new("cow", "mooo"),
        };

        var ruleAttributes = new Dictionary<string, string>
        {
            { "dog", "bar?" },
            { "cow", "mooo" },
        };

        Assert.True(Matcher.AttributeMatch(tags, ruleAttributes));
    }

    [Fact]
    public void TestAttributeMatchingWithARepeatedTagKeyOfWhichOneValueMatches()
    {
        var tags = new List<KeyValuePair<string, object?>>
        {
            new("dog", "woof"),
            new("dog", "bark"),
        };

        Assert.True(Matcher.AttributeMatch(tags, new Dictionary<string, string> { { "dog", "bar?" } }));
        Assert.False(Matcher.AttributeMatch(tags, new Dictionary<string, string> { { "dog", "meow" } }));
    }

    [Fact]
    public void TestAttributeMatchingWithoutSpanTags()
    {
        var ruleAttributes = new Dictionary<string, string>
        {
            { "dog", "bar?" },
            { "cow", "mooo" },
        };

        Assert.False(Matcher.AttributeMatch([], ruleAttributes));
        Assert.False(Matcher.AttributeMatch(null, ruleAttributes));
    }

    [Fact]
    public void WildcardMatchWithCatastrophicPatternIsFast()
    {
        var globPattern = "*a*a*a*a*a*a*a*a*b";
        var maliciousInput = new string('a', 100_000);

        var stopwatch = Stopwatch.StartNew();
        var result = Matcher.WildcardMatch(maliciousInput, globPattern);
        stopwatch.Stop();

        Assert.False(result);

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"WildcardMatch took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void WildcardMatchOfLongValueWithLongPatternIsFast()
    {
        var input = "/" + new string('a', 8000);

        // The text after the last wildcard has to be matched only once, at the end of the value.
        string[] globPatterns =
        [
            "*" + new string('a', 1000) + "b",
            "*" + new string('?', 4000) + "#",
            "*" + new string('a', 100) + "*" + new string('?', 4000) + "#",
        ];

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 100; i++)
        {
            foreach (var globPattern in globPatterns)
            {
                Assert.False(Matcher.WildcardMatch(input, globPattern));
            }
        }

        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"WildcardMatch took {stopwatch.Elapsed}.");
    }

    [Fact]
    public void WildcardMatchOfLongValueWithMultipleWildcardsIsFast()
    {
        // Realistic globs of per-resource rules, and a value of just under 8 KiB (about the longest request
        // line most front ends accept) that repeats their first segments but never contains the last one.
        string[] globPatterns =
        [
            "/api/*/users/*/orders/*",
            "/api/*/users/*/invoices/*",
            "/api/*/users/*/payments/*",
            "/api/*/users/*/refunds/*",
            "/api/*/users/*/addresses/*",
        ];

        var builder = new StringBuilder();
        while (builder.Length + "/api//users/".Length <= 8000)
        {
            builder.Append("/api//users/");
        }

        var input = builder.ToString();

        var stopwatch = Stopwatch.StartNew();
        foreach (var globPattern in globPatterns)
        {
            Assert.False(Matcher.WildcardMatch(input, globPattern));
        }

        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"Matching a {input.Length} character value against {globPatterns.Length} globs took {stopwatch.Elapsed}.");
    }
}
