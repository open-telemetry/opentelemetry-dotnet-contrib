// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

namespace OpenTelemetry.Sampler.AWS;

internal static class Matcher
{
    public static readonly IReadOnlyDictionary<string, string> XRayCloudPlatform = new Dictionary<string, string>()
    {
        { "aws_ec2", "AWS::EC2::Instance" },
        { "aws_ecs", "AWS::ECS::Container" },
        { "aws_eks", "AWS::EKS::Container" },
        { "aws_elastic_beanstalk", "AWS::ElasticBeanstalk::Environment" },
        { "aws_lambda", "AWS::Lambda::Function" },
    };

    public static bool WildcardMatch(string? text, string? globPattern)
    {
        if (globPattern == "*")
        {
            return true;
        }

        if (text == null || globPattern == null)
        {
            return false;
        }

        if (globPattern.Length == 0)
        {
            return text.Length == 0;
        }

        // As in the X-Ray sampler of OpenTelemetry Java, a pattern with wildcards is matched
        // case-sensitively, while a pattern without wildcards is compared case-insensitively.
        foreach (var c in globPattern)
        {
            if (c is '*' or '?')
            {
                return GlobMatch(text, globPattern);
            }
        }

        return string.Equals(text, globPattern, StringComparison.OrdinalIgnoreCase);
    }

    public static bool AttributeMatch(IEnumerable<KeyValuePair<string, object?>>? tags, Dictionary<string, string>? ruleAttributes)
    {
        if (ruleAttributes == null || ruleAttributes.Count == 0)
        {
            return true;
        }

        if (tags == null)
        {
            return false;
        }

        // Every attribute of the rule must be matched by a tag. A tag key may be repeated, so it is the
        // attributes of the rule which are counted rather than the tags which match one of them.
        foreach (var attribute in ruleAttributes)
        {
            var matched = false;

            foreach (var tag in tags)
            {
                if (ruleAttributes.Comparer.Equals(tag.Key, attribute.Key) &&
                    WildcardMatch(tag.Value?.ToString(), attribute.Value))
                {
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static bool GlobMatch(string text, string globPattern)
    {
        // Matches the whole text against a glob pattern in which '*' matches any sequence of characters
        // (including none) and '?' matches any single character. Only the most recent '*' is ever
        // backtracked to, so the time taken is at most proportional to text.Length * globPattern.Length
        // whatever the input, and no memory is allocated.
        var textIndex = 0;
        var patternIndex = 0;
        var lastStarIndex = globPattern.Length - 1;
        while (lastStarIndex >= 0 && globPattern[lastStarIndex] != '*')
        {
            lastStarIndex--;
        }

        // The position of the most recent '*' in the pattern, and of the text it was matched at.
        var starIndex = -1;
        var starTextIndex = 0;

        while (textIndex < text.Length)
        {
            if (patternIndex < globPattern.Length)
            {
                var c = globPattern[patternIndex];

                if (c == '*')
                {
                    if (patternIndex == lastStarIndex)
                    {
                        // What follows the last '*' can only match the end of the text, so compare
                        // it there once instead of at every position the '*' could end at.
                        return EndsWithGlob(text, textIndex, globPattern, patternIndex + 1);
                    }

                    // Let the '*' match nothing for now.
                    starIndex = patternIndex++;
                    starTextIndex = textIndex;
                    continue;
                }

                if (c == '?' || c == text[textIndex])
                {
                    patternIndex++;
                    textIndex++;
                    continue;
                }
            }

            if (starIndex < 0)
            {
                return false;
            }

            // Let the most recent '*' match one more character and try the rest of the pattern again.
            patternIndex = starIndex + 1;
            textIndex = ++starTextIndex;
        }

        // All of the text has been matched, so the rest of the pattern matches only if it is all '*'.
        while (patternIndex < globPattern.Length && globPattern[patternIndex] == '*')
        {
            patternIndex++;
        }

        return patternIndex == globPattern.Length;
    }

    private static bool EndsWithGlob(string text, int textIndex, string globPattern, int suffixIndex)
    {
        // Whether the pattern from suffixIndex, which has no '*', matches the end of the text,
        // given that the text before textIndex has been matched already.
        var suffixLength = globPattern.Length - suffixIndex;
        var offset = text.Length - suffixLength;
        if (offset < textIndex)
        {
            return false;
        }

        for (var i = 0; i < suffixLength; i++)
        {
            var c = globPattern[suffixIndex + i];
            if (c != '?' && c != text[offset + i])
            {
                return false;
            }
        }

        return true;
    }
}
