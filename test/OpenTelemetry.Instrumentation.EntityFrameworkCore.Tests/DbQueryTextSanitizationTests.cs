// Copyright The OpenTelemetry Authors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Microsoft.Data.Sqlite;
using OpenTelemetry.Instrumentation.EntityFrameworkCore.Implementation;
using OpenTelemetry.Trace;

namespace OpenTelemetry.Instrumentation.EntityFrameworkCore.Tests;

public class DbQueryTextSanitizationTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void SuppressedResultDoesNotEmitQueryText(bool emitOldAttributes, bool emitNewAttributes)
    {
        using var activity = new Activity("original").Start();
        activity.SetTag("existing", "value");

        EntityFrameworkQueryTextProcessor.ApplyResult(
            activity,
            "SELECT 'secret'",
            DbQueryTextSanitizationResult.Suppress,
            emitOldAttributes,
            emitNewAttributes);

        var tag = Assert.Single(activity.TagObjects);
        Assert.Equal("existing", tag.Key);
        Assert.Equal("value", tag.Value);
        Assert.Equal("original", activity.DisplayName);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void NullQueryTextDoesNotEmitQueryAttributes(bool emitOldAttributes, bool emitNewAttributes)
    {
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(
            activity,
            commandText: null,
            providerName: "Microsoft.EntityFrameworkCore.Sqlite",
            emitOldAttributes,
            emitNewAttributes);

        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbStatement);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbQueryText);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbQuerySummary);
        Assert.Equal("original", activity.DisplayName);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AmbiguousSqliteAttachDoesNotEmitQueryAttributes(bool emitOldAttributes, bool emitNewAttributes)
    {
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(
            activity,
            "ATTACH DATABASE 'other.db' AS (SELECT 'reports') KEY opaquevalue",
            providerName: "Microsoft.EntityFrameworkCore.Sqlite",
            emitOldAttributes,
            emitNewAttributes);

        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbStatement);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbQueryText);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbQuerySummary);
        Assert.Equal("original", activity.DisplayName);
    }

    [Theory]
    [InlineData("\uFEFFPRAGMA key = example", "\uFEFFPRAGMA key = ?")]
    [InlineData("ATTACH DATABASE ':memory:' AS (key)", "ATTACH DATABASE ? AS (key)")]
    public void SqliteEmitsSanitizedQueryTextInBothAttributeModes(string sql, string expected)
    {
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(
            activity,
            sql,
            providerName: "Microsoft.EntityFrameworkCore.Sqlite",
            emitOldAttributes: true,
            emitNewAttributes: true);

        Assert.Equal(expected, activity.GetTagValue(SemanticConventions.AttributeDbStatement));
        Assert.Equal(expected, activity.GetTagValue(SemanticConventions.AttributeDbQueryText));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CommentOnlySqlEmitsEmptyQueryText(bool emitOldAttributes, bool emitNewAttributes)
    {
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(
            activity,
            "-- application comment",
            providerName: "Microsoft.EntityFrameworkCore.Sqlite",
            emitOldAttributes,
            emitNewAttributes);

        Assert.Equal(emitOldAttributes ? string.Empty : null, activity.GetTagValue(SemanticConventions.AttributeDbStatement));
        Assert.Equal(emitNewAttributes ? string.Empty : null, activity.GetTagValue(SemanticConventions.AttributeDbQueryText));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeDbQuerySummary));
        Assert.Equal("original", activity.DisplayName);
    }

    [Fact]
    public void EmptyOriginalSqlIsNotParserSuppression()
    {
        var result = EntityFrameworkQueryTextProcessor.SanitizeQueryText(
            new DbQueryTextSanitizationContext("Microsoft.EntityFrameworkCore.Sqlite", string.Empty, null));

        Assert.True(result.IsSanitized);
        Assert.False(result.SuppressQueryText);
        Assert.Equal(string.Empty, result.QueryText);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Contoso.Data.CustomCommand")]
    public void UnknownProviderDoesNotEmitRawQueryText(string? providerName)
    {
        const string queryText = "SELECT * FROM items WHERE token = 'opaquevalue'";
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(activity, queryText, providerName, emitOldAttributes: true, emitNewAttributes: true);

        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbStatement);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbQueryText);
        Assert.DoesNotContain(activity.TagObjects, tag => tag.Key == SemanticConventions.AttributeDbQuerySummary);
        Assert.Equal("original", activity.DisplayName);
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Sqlite")]
    [InlineData("FirebirdSql.EntityFrameworkCore.Firebird")]
    [InlineData("IBM.EntityFrameworkCore")]
    [InlineData("IBM.Data.DB2.DB2Command")]
    [InlineData("IBM.Data.Db2.DB2Command")]
    public void SessionSensitiveDoubleQuotedLiteralIsRedactedFromOldAndNewQueryText(string providerName)
    {
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(
            activity,
            "SELECT \"opaquevalue\"",
            providerName,
            emitOldAttributes: true,
            emitNewAttributes: true);

        Assert.Equal("SELECT ?", activity.GetTagValue(SemanticConventions.AttributeDbStatement));
        Assert.Equal("SELECT ?", activity.GetTagValue(SemanticConventions.AttributeDbQueryText));
        Assert.DoesNotContain("opaquevalue", activity.DisplayName, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Couchbase.EntityFrameworkCore")]
    [InlineData("Couchbase.EntityFrameworkCore.Storage.Internal")]
    public void CouchbaseQueryTextIsNotEmittedUnsanitized(string providerName)
    {
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(
            activity,
            "UPDATE `b`.`s`.`users` SET note = \"opaquevalue\" WHERE email = 'opaquevalue'",
            providerName,
            emitOldAttributes: true,
            emitNewAttributes: true);

        Assert.DoesNotContain(activity.TagObjects, tag => tag.Value is string value && value.Contains("opaquevalue", StringComparison.Ordinal));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeDbStatement));
        Assert.Null(activity.GetTagValue(SemanticConventions.AttributeDbQueryText));
    }

    [Theory]
    [InlineData("Microsoft.EntityFrameworkCore.Cosmos")]
    [InlineData("MongoDB.EntityFrameworkCore")]
    public void KnownNonSqlProviderPreservesQueryText(string providerName)
    {
        const string queryText = "find({name: 'opaquevalue'})";
        using var activity = new Activity("original").Start();

        EntityFrameworkQueryTextProcessor.Apply(activity, queryText, providerName, emitOldAttributes: false, emitNewAttributes: true);

        Assert.Equal(queryText, activity.GetTagValue(SemanticConventions.AttributeDbQueryText));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("provider", null)]
    [InlineData(null, "SELECT ?")]
    [InlineData("provider", "SELECT ?")]
    public void ContextCanBeUsedAsDictionaryKeyWithNullableValues(string? providerName, string? queryText)
    {
        var context = new DbQueryTextSanitizationContext(providerName, queryText, null);
        var equivalent = new DbQueryTextSanitizationContext(
            providerName is null ? null : new string(providerName.ToCharArray()),
            queryText is null ? null : new string(queryText.ToCharArray()),
            null);
        var contexts = new Dictionary<DbQueryTextSanitizationContext, string> { [context] = "cached" };

        Assert.Equal("cached", contexts[equivalent]);
        Assert.True(context == equivalent);
        Assert.False(context != equivalent);
        Assert.True(context.Equals((object)equivalent));

        if (providerName is null && queryText is null)
        {
            Assert.Equal("cached", contexts[default]);
        }
    }

    [Fact]
    public void ContextEqualityUsesCommandIdentity()
    {
        using var command = new SqliteCommand("SELECT 1");
        using var otherCommand = new SqliteCommand("SELECT 1");
        var context = new DbQueryTextSanitizationContext("provider", "SELECT 1", command);
        var equivalent = new DbQueryTextSanitizationContext("provider", "SELECT 1", command);
        var different = new DbQueryTextSanitizationContext("provider", "SELECT 1", otherCommand);
        var contexts = new Dictionary<DbQueryTextSanitizationContext, string> { [context] = "cached" };

        Assert.Equal("cached", contexts[equivalent]);
        Assert.False(context == different);
        Assert.True(context != different);
        Assert.False(contexts.TryGetValue(different, out _));

        command.CommandText = "SELECT 2";

        Assert.Equal("cached", contexts[equivalent]);
    }

    [Fact]
    public void ResultsCanBeUsedAsDictionaryKeysWithNullableValues()
    {
        var results = new Dictionary<DbQueryTextSanitizationResult, string>
        {
            [default] = "unchanged",
            [DbQueryTextSanitizationResult.Suppress] = "suppressed",
            [DbQueryTextSanitizationResult.Sanitized("SELECT ?")] = "sanitized",
            [DbQueryTextSanitizationResult.Sanitized("SELECT ?", "SELECT")] = "summarized",
        };

        Assert.Equal("unchanged", results[DbQueryTextSanitizationResult.NotSanitized]);
        Assert.Equal("suppressed", results[DbQueryTextSanitizationResult.Suppress]);
        Assert.Equal("sanitized", results[DbQueryTextSanitizationResult.Sanitized("SELECT ?")]);
        Assert.Equal("summarized", results[DbQueryTextSanitizationResult.Sanitized("SELECT ?", "SELECT")]);
        Assert.False(results.TryGetValue(DbQueryTextSanitizationResult.Sanitized("select ?"), out _));
        Assert.False(results.TryGetValue(DbQueryTextSanitizationResult.Sanitized("SELECT ?", "select"), out _));

        var sanitized = DbQueryTextSanitizationResult.Sanitized("SELECT ?");
        var equivalent = DbQueryTextSanitizationResult.Sanitized("SELECT ?");

        Assert.True(sanitized == equivalent);
        Assert.False(sanitized != equivalent);
        Assert.True(sanitized.Equals((object)equivalent));
        Assert.False(sanitized == DbQueryTextSanitizationResult.NotSanitized);
        Assert.True(sanitized != DbQueryTextSanitizationResult.Suppress);
    }
}
