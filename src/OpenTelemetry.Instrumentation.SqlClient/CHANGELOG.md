# Changelog

## Unreleased

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* Keep command spans and duration metrics tied to the correct execution.
  ([#6233](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6233))

* Prevent recursive trace context propagation. Keep tracing application
  queries that match the internal propagation query.
  ([#6233](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6233))

* Improve SQL credential sanitization and redact double-quoted identifiers
  because those tokens can also be string literals.
  ([#6254](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6254))

* Keep bracketed aliases of redacted table names out of query summaries.
  ([#6254](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6254))

## 1.21.0

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.20.2

Released 2026-Nov-06

* Fixed `db.query.summary` so that a delimited identifier, such as `[Orders]` or
  `[dbo].[Orders]`, is captured wherever an undelimited identifier would be
  (for example after `INSERT INTO`, `EXEC`, `CREATE TABLE` or a `JOIN` which
  follows an `ON` clause), instead of only in a `FROM` clause.
  ([#5816](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5816))

* Fixed a bracketed identifier which contains quotes and a comment marker, such
  as `[Orders''--]`, being parsed as SQL, which truncated the sanitized query
  text and left a literal after it unsanitized if it was on a later line.
  ([#5827](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5827))

* Fixed the time taken to sanitize a statement when it contains many `IN (` lists
  which are not terminated.
  ([#5827](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5827))

* Fixed literals in a list of values in brackets (e.g. `['a', 'b']`) being left
  unsanitized if the list starts with a string in dollar quotes, a string with a
  prefix, a number or a comment, or has a comment which contains a closing
  bracket.
  ([#5827](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5827))

* Updated Semantic Conventions version to `1.45.0`.
  ([#5833](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5833))

* Fixed `db.query.summary` so that a multi-part name which mixes undelimited
  and delimited parts, such as `dbo.[Orders]`, or which has whitespace around
  a period, such as `dbo . Orders` or `[dbo] . [Orders]`, is captured whole,
  and so that a trailing period is no longer left in the summary when no
  further part of the name follows it. As the summary is used to name the
  span, the names of affected spans change.
  ([#5822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5822))

* Fixed `db.query.summary` so that the table name is included for a
  `TRUNCATE` statement, with or without `TABLE`, for example
  `TRUNCATE TABLE Orders` rather than `TRUNCATE TABLE`.
  ([#5822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5822))

* Fixed the cache of sanitized SQL statements retaining statements of any
  length for the lifetime of the process. Statements longer than 8192
  characters are no longer cached.
  ([#5869](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5869))

* The attributes of the `db.client.operation.duration` metric are no longer
  affected by tags set on the command's activity by processors or by
  `EnrichWithSqlCommand`.
  ([#5865](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5865))

* Fixed a memory leak on .NET Framework when a command executed asynchronously
  fails before it is sent. Upgrade to apply the fix.
  ([#5872](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5872))

* Fixed the activity of a command executed asynchronously (for example with
  `ExecuteNonQueryAsync()`) being left as `Activity.Current` after the command
  completed, which made every later command executed by the same method a child
  of it and retained them all for as long as the method ran. The activity of a
  command is no longer `Activity.Current` while the command executes or while
  `Filter` and `EnrichWithSqlCommand` run, so use the `activity` argument of
  `EnrichWithSqlCommand` instead.
  ([#5866](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5866))

* Fixed a memory leak on .NET when a command executed asynchronously is
  started with a `CancellationToken` that is already cancelled and has no
  activity.
  ([#5924](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5924))

* Fixed redaction of login and user names in additional `CREATE`, `ALTER` and
  `DROP` statement positions, including references after `FOR LOGIN` and
  `WITH NAME =`, and names containing combining marks.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed `db.query.summary` for identifiers beginning with SQL keywords and
  login or user statements in multi-statement commands.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed query sanitization after bracketed identifiers containing apostrophes
  and after dollar signs in identifiers, temporary table names and variables.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed query sanitization of hexadecimal literals preceded by a unary plus.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed literals being left unsanitized in malformed SQL Server queries when
  escaped brackets extend an identifier beyond its 128-character limit.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

## 1.20.1

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.20.0

Released 2026-Oct-15

* Fixed `db.query.summary` so that a delimited identifier containing an escaped
  closing bracket, such as `[Tab]]le]`, is captured whole instead of being
  truncated at the escape.
  ([#5237](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5237))

* Fixed `db.client.operation.duration` metrics on .NET having different
  attributes depending on whether the command was sampled. When not sampled,
  the `db.operation.name` and `db.query.summary` attributes were missing for
  stored procedures, and the `error.type` and `db.response.status_code`
  attributes were missing for commands which failed.
  ([#5471](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5471))

* Fixed `db.client.operation.duration` metrics on .NET Framework not including
  the `db.namespace`, `server.address` and `server.port` attributes for commands
  which are not sampled.
  ([#5471](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5471))

* Fixed exception messages being exported as the span status description on .NET.
  The message is still recorded when `RecordException` is enabled.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Fixed query sanitization so that literals are no longer left unsanitized in
  `db.statement`, `db.query.text` and `db.query.summary` after a quote inside a
  quoted identifier or inside an array in a `FROM` clause.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Fixed query sanitization of nested block comments, PostgreSQL escape strings
  (`E'...'`), Oracle alternative quoting (`q'[...]'`), MySQL/MariaDB `#`
  comments, and of MySQL/MariaDB double-quoted strings, quoted identifiers and
  dollar-quoted strings inside `IN (...)` lists.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Fixed query sanitization so that the whole of a quoted login or user name
  (for example `CREATE LOGIN [COMPANY\name]`) is redacted.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Fixed `db.query.summary` treating a word which only differs from a keyword
  by its first character (for example `Xrom`) as that keyword.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Fixed the cache of parsed data sources growing without bound when many
  distinct data sources are used.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Fixed .NET Framework `db.client.operation.duration` metrics not being
  recorded when only metrics are enabled and another `ActivityListener` samples
  the command's activity.
  ([#5447](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5447))

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.19.0

Released 2026-Sep-18

* Fixed .NET Framework `db.client.operation.duration` metrics to consistently
  include the `db.query.summary` attribute, regardless of sampling decision,
  preventing the same query from being split across inconsistent metric series.
  ([#5209](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5209))

* Fixed .NET Framework command correlation for `db.client.operation.duration`
  metrics when command execution overlaps, or only metrics are being recorded.
  ([#5209](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5209))

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.18.0

Released 2026-Aug-21

* Fixed query sanitization so that a `)` inside a value or a comment in an
  `IN (...)` clause no longer causes the values which follow it to be left
  unsanitized.
  ([#4929](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4929))

* Fixed query sanitization so that literals are still redacted after the
  `db.query.summary` length limit is reached.
  ([#4929](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4929))

* Updated Semantic Conventions version to
  [v1.44.0](https://github.com/open-telemetry/semantic-conventions/blob/v1.44.0/docs/db/sql-server.md).
  ([#4625](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4625))

* Add the `db.response.returned_rows` attribute to the spans for commands
  executed with `ExecuteNonQuery()` or `ExecuteScalar()` when the
  `OTEL_DOTNET_EXPERIMENTAL_SQLCLIENT_ENABLE_RECORD_RETURNED_ROWS` environment
  variable is set to `true`. The value is derived from the SqlClient connection
  statistics. Not supported on .NET Framework.
  ([#4625](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4625))

* Fixed the `db.client.operation.duration` metric reporting an incorrect duration
  for commands which are not recorded as spans.
  ([#4625](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4625))

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.17.0

Released 2026-Jul-17

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 1.16.0

Released 2026-Jun-24

* Fix `SqlClientTraceInstrumentationOptions` leaking across multiple tracer
  provider registrations.
  ([#4267](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4267))

* Add support for native AoT on .NET 8+.
  ([#4062](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4062))

* Fix SQL query text sanitization for malformed bracketed identifiers in `FROM`
  clauses to avoid leaking following literal values.
  ([#4317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4317))

* Fix SQL query text sanitization performance for malformed `FROM` clauses with
  repeated unterminated bracketed identifiers.
  ([#4339](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4339))

* Fix `SqlClientTraceInstrumentationOptions.EnableTraceContextPropagation` to behave
  correctly when `ActivityTraceFlags.RandomTraceId` is available.
  ([#4397](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4397))

* Fix `db.query.parameter.<key>` attributes to always emit the value as a string.
  ([#4395](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4395))

* Fix `SqlConnectionDetails` to parse PostgreSQL data source URIs correctly.
  ([#4444](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4444))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

## 1.15.2

Released 2026-Apr-21

* Fix `IndexOutOfRangeException` when parsing SQL statements.
  ([#4139](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4139))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.15.1

Released 2026-Mar-04

* Fix incorrect `db.query.summary` when table names include a schema and are
  enclosed in brackets (e.g. `[dbo].[Person]`).
  ([#3897](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3897))

## 1.15.0

Released 2026-Jan-28

## 1.15.0-rc.1

Released 2026-Jan-21

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 1.14.0-rc.1

Released 2026-Jan-13

* Remove support for the `OTEL_SEMCONV_STABILITY_OPT_IN` configuration option.
  Previously, the old conventions were emitted by default with the option to emit
  the stable conventions. Now, only the stable conventions are supported.
  ([#3592](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3592))

* Improve SQL parsing for sanitization and summary generation. Support additional
  cases for escaped identifiers. Optimize performance of parsing logic.
  ([#3627](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3627))

* Improve SQL parsing for sanitization for Unicode string literals.
  ([#3662](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3662))

* Sanitize the object name for SQL query text using the LOGIN or USER keywords and
  remove from query summaries.
  ([#3663](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3663))

* Improve SQL parsing to generate query summaries for more T-SQL keywords.
  ([#3671](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3671))

* Make additional attributes available on `Activity` start. The full list of
  attributes available at time of sampling now conforms with the
  [semantic conventions](https://github.com/open-telemetry/semantic-conventions/blob/v1.33.0/docs/database/database-spans.md#span-definition).
  ([#3675](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3675))

* Metrics and spans report telemetry schema URL v1.33.0.
  ([#3680](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3680))

## 1.14.0-beta.1

Released 2025-Nov-13

* Add support for .NET 10.0.
  ([#2822](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2822))

* Update .NET 10.0 NuGet package versions from `10.0.0-rc.2.25502.107` to `10.0.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.13.0-beta.2

Released 2025-Nov-03

* Fix diacritic identifier parsing hang and improve FROM clause parsing.
([#3368](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3368))

## 1.13.0-beta.1

Released 2025-Oct-22

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.12.0-beta.3

Released 2025-Sep-25

* Add `db.query.parameter.<key>` attribute(s) to query spans if opted into using
  the `OTEL_DOTNET_EXPERIMENTAL_SQLCLIENT_ENABLE_TRACE_DB_QUERY_PARAMETERS`
  environment variable. Not supported on .NET Framework.
  ([#3015](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3015),
  [#3081](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3081))

* Fix activities not being stopped on .NET Framework when using a global activity
  listener.
  ([#3041](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3041))

* **Breaking change**: The `SetDbStatementForText` property has been removed.
  Behaviors related to this option are now always enabled.
  ([#3072](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3072))

* **Breaking change**: The `Enrich`, `Filter` and `RecordException` properties have
  been removed for .NET Framework where they were non-functional.
  ([#3079](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3079))

* **Breaking change**: The `Enrich` property has been renamed to
  `EnrichWithSqlCommand` and no longer passes an event name to the delegate.
  ([#3080](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3080))

## 1.12.0-beta.2

Released 2025-Jul-15

* Add the `db.operation.name` attribute when `CommandType` is
  `StoredProcedure` to conform to the new semantic conventions.
  This affects you if you have opted into the new conventions.
  ([#2800](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2800))

* Add the `db.query.summary` attribute. This affects you if you have opted into
  the new conventions.
  ([#2811](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2811))

* Added `OTEL_DOTNET_EXPERIMENTAL_SQLCLIENT_ENABLE_TRACE_CONTEXT_PROPAGATION`
  environment variable to propagate trace context to SQL Server databases.
  This will remain experimental while the [specification](https://github.com/open-telemetry/semantic-conventions/blob/main/docs/db/sql-server.md#context-propagation)
  remains in development.
  It is now only available on .NET 8 and newer.
  ([#2709](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2709))

  > Propagate `traceparent` information to SQL Server databases
    (see [SET CONTEXT_INFO](https://learn.microsoft.com/en-us/sql/t-sql/statements/set-context-info-transact-sql?view=sql-server-ver16)).
    Note that this option incurs an additional round-trip to the database.

## 1.12.0-beta.1

Released 2025-May-06

* Fix issue where IPv6 addresses were improperly parsed from the the
  connection's `DataSource` when used to populate the `server.address`
  attribute.
  ([#2674](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2674))

* Updates have been made to adhere to recent changes in the new semantic
  conventions. These affect you if you have opted in to the new conventions.
  When `CommandType` is `StoredProcedure`, the `db.stored_procedure.name` has
  been added and the `db.query.text`, `db.operation.name`, and
  `db.collection.name` attributes have been removed.
  ([#2693](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2693))

* Updated OpenTelemetry core component version(s) to `1.12.0`.
  ([#2725](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2725))

* Fixes an issue that throws `IndexOutOfRangeException` in `SqlProcessor` when the
  SQL statement ends with the beginning of a keyword such as `UPDATE`.
  ([#2674](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2674))

## 1.11.0-beta.2

Released 2025-Mar-05

* Updated OpenTelemetry core component version(s) to `1.11.2`.
  ([#2582](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2582))

## 1.11.0-beta.1

Released 2025-Jan-27

* **Breaking change** The `EnableConnectionLevelAttributes` option has been removed.
  ([#2414](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2414))

* The `db.client.operation.duration` histogram (measured in seconds) produced by
  the metrics instrumentation in this package now uses the [Advice API](https://github.com/open-telemetry/opentelemetry-dotnet/blob/core-1.10.0/docs/metrics/customizing-the-sdk/README.md#explicit-bucket-histogram-aggregation)
  to set default explicit buckets following the [OpenTelemetry Specification](https://github.com/open-telemetry/semantic-conventions/blob/v1.29.0/docs/database/database-metrics.md).
  ([#2430](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2430))

* Enabling `SetDbStatementForText` will no longer capture the raw query text.
  The query is now sanitized. Literal values in the query text are replaced
  by a `?` character.
  ([#2446](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2446))

* Updated OpenTelemetry core component version(s) to `1.11.1`.
  ([#2477](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2477))

## 1.10.0-beta.1

Released 2024-Dec-09

* Drop support for .NET 6 as this target is no longer supported.
  ([#2159](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2159))

* The new database semantic conventions can be opted in to by setting
  the `OTEL_SEMCONV_STABILITY_OPT_IN` environment variable. This allows for a
  transition period for users to experiment with the new semantic conventions
  and adapt as necessary. The environment variable supports the following
  values:
  * `database` - emit the new, frozen (proposed for stable) database
  attributes, and stop emitting the old experimental database
  attributes that the instrumentation emitted previously.
  * `database/dup` - emit both the old and the frozen (proposed for stable) database
  attributes, allowing for a more seamless transition.
  * The default behavior (in the absence of one of these values) is to continue
  emitting the same database semantic conventions that were emitted in
  the previous version.
  * Note: this option will be removed after the new database
  semantic conventions is marked stable. At which time this
  instrumentation can receive a stable release, and the old database
  semantic conventions will no longer be supported. Refer to the
  specification for more information regarding the new database
  semantic conventions for
  [spans](https://github.com/open-telemetry/semantic-conventions/blob/v1.28.0/docs/database/database-spans.md).
  ([#2229](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2229),
   [#2277](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2277),
   [#2262](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2262),
   [#2279](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2279))

* **Breaking change**: The `peer.service` and `server.socket.address` attributes
  are no longer emitted. Users should rely on the `server.address` attribute
  for the same information. Note that `server.address` is only included when
  the `EnableConnectionLevelAttributes` option is enabled.
  ([#2229](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2229))

* **Breaking change**: When `EnableConnectionLevelAttributes` is enabled, the
  `server.port` attribute will now be written as an integer to be compliant with
  the [semantic conventions](https://github.com/open-telemetry/semantic-conventions/blob/main/docs/attributes-registry/server.md).
  Previously, it was written as a string.
  ([#2233](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2233))

* The `EnableConnectionLevelAttributes` option is now enabled by default.
  ([#2249](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2249))

* The following attributes are now provided when starting an activity for a database
  call: `db.system`, `db.name` (old conventions), `db.namespace` (new conventions),
  `server.address`, and `server.port`. These attributes are now available for sampling
  decisions.
  ([#2277](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2277))

* **Breaking change**: The `SetDbStatementForStoredProcedure` option has been removed.
  ([#2284](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2284))

* Add support for metric `db.client.operation.duration`
  from [new database semantic conventions](https://github.com/open-telemetry/semantic-conventions/blob/v1.28.0/docs/database/database-metrics.md#metric-dbclientoperationduration)
  on .NET 8+.
  ([#2309](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2309))

* Add support for metric `db.client.operation.duration`
  from [new database semantic conventions](https://github.com/open-telemetry/semantic-conventions/blob/v1.28.0/docs/database/database-metrics.md#metric-dbclientoperationduration)
  on .NET Framework.
  ([#2311](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2311))
  * Only the following attributes are available when a trace is not captured:
  `db.system`, `db.response.status_code`, and `error.type`

* Updated OpenTelemetry core component version(s) to `1.10.0`.
  ([#2317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2317))

## 1.9.0-beta.1

Released 2024-Jun-17

* `ActivitySource.Version` is set to NuGet package version.
  ([#5498](https://github.com/open-telemetry/opentelemetry-dotnet/pull/5498))

* Updated OpenTelemetry core component version(s) to `1.9.0`.
  ([#1888](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1888))

## 1.8.0-beta.1

Released 2024-Apr-04

## 1.7.0-beta.1

Released 2024-Feb-09

* Removed support for the `OTEL_SEMCONV_STABILITY_OPT_IN` environment variable
  which toggled the use of the new conventions for the
  [server, client, and shared network attributes](https://github.com/open-telemetry/semantic-conventions/blob/v1.23.0/docs/general/attributes.md#server-client-and-shared-network-attributes).
  Now that this suite of attributes are stable, this instrumentation will only
  emit the new attributes.
  ([#5270](https://github.com/open-telemetry/opentelemetry-dotnet/pull/5270))

* **Breaking Change**: Renamed `SqlClientInstrumentationOptions` to
  `SqlClientTraceInstrumentationOptions`.
  ([#5285](https://github.com/open-telemetry/opentelemetry-dotnet/pull/5285))

* **Breaking Change**: Stop emitting `db.statement_type` attribute.
  This attribute was never a part of the [semantic conventions](https://github.com/open-telemetry/semantic-conventions/blob/v1.24.0/docs/database/database-spans.md#call-level-attributes).
  ([#5301](https://github.com/open-telemetry/opentelemetry-dotnet/pull/5301))

## 1.6.0-beta.3

Released 2023-Nov-17

* Updated `Microsoft.Extensions.Configuration` and
  `Microsoft.Extensions.Options` package version to `8.0.0`.
  ([#5051](https://github.com/open-telemetry/opentelemetry-dotnet/pull/5051))

## 1.6.0-beta.2

Released 2023-Oct-26

## 1.5.1-beta.1

Released 2023-Jul-20

* The new network semantic conventions can be opted in to by setting
  the `OTEL_SEMCONV_STABILITY_OPT_IN` environment variable. This allows for a
  transition period for users to experiment with the new semantic conventions
  and adapt as necessary. The environment variable supports the following
  values:
  * `http` - emit the new, frozen (proposed for stable) networking
  attributes, and stop emitting the old experimental networking
  attributes that the instrumentation emitted previously.
  * `http/dup` - emit both the old and the frozen (proposed for stable)
  networking attributes, allowing for a more seamless transition.
  * The default behavior (in the absence of one of these values) is to continue
  emitting the same network semantic conventions that were emitted in
  `1.5.0-beta.1`.
  * Note: this option will eventually be removed after the new
  network semantic conventions are marked stable. Refer to the
  specification for more information regarding the new network
  semantic conventions for
  [spans](https://github.com/open-telemetry/semantic-conventions/blob/v1.21.0/docs/database/database-spans.md).
  ([#4644](https://github.com/open-telemetry/opentelemetry-dotnet/pull/4644))

## 1.5.0-beta.1

Released 2023-Jun-05

* Bumped the package version to `1.5.0-beta.1` to keep its major and minor
  version in sync with that of the core packages. This would make it more
  intuitive for users to figure out what version of core packages would work
  with a given version of this package. The pre-release identifier has also been
  changed from `rc` to `beta` as we believe this more accurately reflects the
  status of this package. We believe the `rc` identifier will be more
  appropriate as semantic conventions reach stability.

## 1.0.0-rc9.14

Released 2023-Feb-24

* Updated OpenTelemetry.Api.ProviderBuilderExtensions dependency to 1.4.0

## 1.4.0-rc9.13

Released 2023-Feb-10

## 1.0.0-rc9.12

Released 2023-Feb-01

## 1.0.0-rc9.11

Released 2023-Jan-09

## 1.0.0-rc9.10

Released 2022-Dec-12

* **Breaking change**: The same API is now exposed for `net462` and
  `netstandard2.0` targets. `SetDbStatement` has been removed. Use
  `SetDbStatementForText` to capture command text and stored procedure names on
  .NET Framework. Note: `Enrich`, `Filter`, `RecordException`, and
  `SetDbStatementForStoredProcedure` options are NOT supported on .NET
  Framework.
  ([#3900](https://github.com/open-telemetry/opentelemetry-dotnet/pull/3900))

* Added overloads which accept a name to the `TracerProviderBuilder`
  `AddSqlClientInstrumentation` extension to allow for more fine-grained options
  management
  ([#3994](https://github.com/open-telemetry/opentelemetry-dotnet/pull/3994))

## 1.0.0-rc9.9

Released 2022-Nov-07

## 1.0.0-rc9.8

Released 2022-Oct-17

* Use `Activity.Status` and `Activity.StatusDescription` properties instead of
  `OpenTelemetry.Trace.Status` and `OpenTelemetry.Trace.Status.Description`
  respectively to set activity status.
  ([#3118](https://github.com/open-telemetry/opentelemetry-dotnet/issues/3118))
  ([#3751](https://github.com/open-telemetry/opentelemetry-dotnet/pull/3751))

* Add support for Filter option for non .NET Framework Targets
  ([#3743](https://github.com/open-telemetry/opentelemetry-dotnet/pull/3743))

## 1.0.0-rc9.7

Released 2022-Sep-29

## 1.0.0-rc9.6

Released 2022-Aug-18

## 1.0.0-rc9.5

Released 2022-Aug-02

* Update the `ActivitySource.Name` from "OpenTelemetry.SqlClient" to
  "OpenTelemetry.Instrumentation.SqlClient".
  ([#3435](https://github.com/open-telemetry/opentelemetry-dotnet/issues/3435))

## 1.0.0-rc9.4

Released 2022-Jun-03

## 1.0.0-rc9.3

Released 2022-Apr-15

* Removes .NET Framework 4.6.1. The minimum .NET Framework version supported is
  .NET 4.6.2.
  ([#3190](https://github.com/open-telemetry/opentelemetry-dotnet/issues/3190))

## 1.0.0-rc9.2

Released 2022-Apr-12

## 1.0.0-rc9.1

Released 2022-Mar-30

## 1.0.0-rc10 (broken. use 1.0.0-rc9.1 and newer)

Released 2022-Mar-04

## 1.0.0-rc9

Released 2022-Feb-02

## 1.0.0-rc8

Released 2021-Oct-08

* Removes .NET Framework 4.5.2 support. The minimum .NET Framework version
  supported is .NET 4.6.1.
  ([#2138](https://github.com/open-telemetry/opentelemetry-dotnet/issues/2138))

## 1.0.0-rc7

Released 2021-Jul-12

## 1.0.0-rc6

Released 2021-Jun-25

## 1.0.0-rc5

Released 2021-Jun-09

## 1.0.0-rc4

Released 2021-Apr-23

* Instrumentation modified to depend only on the API.

* Activities are now created with the `db.system` attribute set for usage during
  sampling.
  ([#1979](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1979))

## 1.0.0-rc3

Released 2021-Mar-19

## 1.0.0-rc2

Released 2021-Jan-29

* Microsoft.Data.SqlClient v2.0.0 and higher is now properly instrumented on
  .NET Framework.
  ([#1599](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1599))

* SqlClientInstrumentationOptions API changes: `SetStoredProcedureCommandName`
  and `SetTextCommandContent` have been renamed to
  `SetDbStatementForStoredProcedure` and `SetDbStatementForText`. They are now
  only available on .NET Core. On .NET Framework they are replaced by a single
  `SetDbStatement` property.

* On .NET Framework, "db.statement_type" attribute is no longer set for
  activities created by the instrumentation.

* New setting on SqlClientInstrumentationOptions on .NET Core: `RecordException`
  can be set to instruct the instrumentation to record SqlExceptions as Activity
  [events](https://github.com/open-telemetry/semantic-conventions/blob/main/docs/exceptions/exceptions-spans.md).
  ([#1592](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1592))

## 1.0.0-rc1.1

Released 2020-Nov-17

* SqlInstrumentation sets ActivitySource to activities created outside
  ActivitySource.
  ([#1515](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1515/))

## 0.8.0-beta.1

Released 2020-Nov-5

## 0.7.0-beta.1

Released 2020-Oct-16

* Instrumentation no longer store raw objects like `object` in
  Activity.CustomProperty. To enrich activity, use the Enrich action on the
  instrumentation.
  ([#1261](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1261))

* Span Status is populated as per new spec
  ([#1313](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1313))

## 0.6.0-beta.1

Released 2020-Sep-15

## 0.5.0-beta.2

Released 2020-08-28

* .NET Core SqlClient instrumentation will now add the raw Command object to the
  Activity it creates
  ([#1099](https://github.com/open-telemetry/opentelemetry-dotnet/pull/1099))

* Renamed from `AddSqlClientDependencyInstrumentation` to
  `AddSqlClientInstrumentation`

## 0.4.0-beta.2

Released 2020-07-24

* First beta release

## 0.3.0-beta

Released 2020-07-23

* Initial release
