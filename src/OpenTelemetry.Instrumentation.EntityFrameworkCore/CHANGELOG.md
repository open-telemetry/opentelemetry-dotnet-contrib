# Changelog

## Unreleased

* Omit query text for the Couchbase provider. Couchbase runs SQL++, which the
  sanitizer does not support, so raw SQL was emitted with its inline values.
  ([#6374](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6374))

## 1.22.0-beta.1

Released 2026-Dec-18

* Updated OpenTelemetry core component version(s) to `1.22.0`.
  ([#6228](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6228))

* Start command spans after the connection opens and preserve the caller's
  trace context when commands finish, including after tracer provider disposal.
  ([#6233](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6233))

* Sanitize SQL for supported providers when EF diagnostics omit `DbContext`.
  ([#6233](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6233))

* **Breaking Change** Redact double-quoted identifiers for SQLite, Firebird,
  Db2, and SQL Server. Ambiguous MySQL/MariaDB and PostgreSQL quoting can
  truncate query text. Omit query details for unknown providers and ambiguous
  SQLite statements. Improve SQLite filename and credential redaction.
  ([#6254](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6254))

* Recognize more SQLite, MySQL, Db2, and SQL Server commands without a `DbContext`
  and use dedicated PostgreSQL and Db2 SQL dialects.
  ([#6254](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6254))

## 1.21.0-beta.2

Released 2026-Nov-18

* Fixed `server.address` and `peer.service` being set to a meaningless value, such
  as the first directory of the path, from the path to the database file when using
  SQLite. These attributes are no longer set for SQLite.
  ([#6076](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/6076))

## 1.21.0-beta.1

Released 2026-Nov-11

* **Breaking Change** Dropped support for `net8.0` and `net9.0`.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Add support for .NET 11.0.
  ([#3867](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3867))

* Updated OpenTelemetry core component version(s) to `1.21.0`.
  ([#5969](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5969))

## 1.20.2-beta.1

Released 2026-Nov-06

* Fixed `db.query.summary` so that a delimited identifier, such as `[Orders]` or
  `[dbo].[Orders]`, is captured wherever an undelimited identifier would be
  (for example after `INSERT INTO`, `EXEC`, `CREATE TABLE` or a `JOIN` which
  follows an `ON` clause), instead of only in a `FROM` clause.
  ([#5816](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5816))

* Fixed suppressed or unsampled nested commands enriching or stopping an outer
  command's activity.
  ([#5821](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5821))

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

* Updated the Semantic Conventions version used for the database semantic
  conventions emitted when `OTEL_SEMCONV_STABILITY_OPT_IN` includes `database`
  or `database/dup` to `1.45.0`.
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

* Fixed provider-specific query sanitization for Cloud Spanner (GoogleSQL)
  literals, comments and escaped backtick identifiers, Firebird `q'...'`
  literals using whitespace or apostrophe delimiters, SQL Server and SQLite
  bracketed identifiers, and databases whose block comments do not nest.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed redaction of login and user names in additional `CREATE`, `ALTER` and
  `DROP` statement positions, MySQL account lists and `RENAME USER`
  statements, including additional Unicode account-name forms and PostgreSQL
  Unicode-escaped identifiers and their `UESCAPE` clauses.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed redaction of Oracle passwords in `IDENTIFIED BY` and `REPLACE`
  clauses, including unquoted and double-quoted values and non-ASCII
  characters, and Teradata `PASSWORD =` values.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed `db.query.summary` for identifiers beginning with SQL keywords and
  login or user statements in multi-statement commands.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed PostgreSQL query sanitization for dollar signs in identifiers,
  including combining marks and supplementary characters before digits,
  and dollar-quoted literals with non-ASCII tags.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed query sanitization so that dollar-prefixed identifiers and parameters
  in MySQL, SQL Server and SQLite, and Oracle conditional compilation
  directives, are not mistaken for dollar-quoted literals.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed query sanitization of PostgreSQL binary/octal literals and digit
  separators, MySQL binary literals, SQLite digit separators, Oracle
  floating-point suffixes, and hexadecimal literals with supported unary
  operators.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed literals being left unsanitized in malformed SQL Server queries when
  escaped brackets extend an identifier beyond its 128-character limit.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed MySQL and MariaDB query sanitization so that adjacent minus signs
  are not mistaken for a comment without following whitespace, and a lone
  carriage return does not end a line comment.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

* Fixed literals inside MySQL and MariaDB executable comments being left
  unsanitized. The remainder of a query after `/*!` or `/*M!` is now omitted
  because its boundary depends on the server version.
  ([#5905](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5905))

## 1.20.1-beta.1

Released 2026-Oct-21

* Updated OpenTelemetry core component version(s) to `1.20.1`.
  ([#5651](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5651))

## 1.20.0-beta.1

Released 2026-Oct-15

* Fixed `db.query.summary` so that a delimited identifier containing an escaped
  closing bracket, such as `[Tab]]le]`, is captured whole instead of being
  truncated at the escape.
  ([#5237](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5237))

* Fixed spans from instrumented ADO.NET providers (for example Npgsql or
  SqlClient) being dropped when `Filter` excludes a command or throws. The
  filtered-out activity is now stopped so that it no longer remains the
  current, non-recorded parent while the command executes.
  ([#5481](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5481))

* Fixed exception messages being exported as the span status description.
  The `error.type` attribute is now set to the type of the exception instead.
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

* Updated OpenTelemetry core component version(s) to `1.20.0`.
  ([#5541](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5541))

## 1.19.1-beta.1

Released 2026-Sep-24

* Updated OpenTelemetry core component version(s) to `1.19.1`.
  ([#5329](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5329))

* Fixed query sanitization so that backslash-escaped quotes (`'a\'b'`) in
  MySQL/MariaDB string literals and PostgreSQL dollar-quoted strings
  (`$$...$$`) are correctly redacted.
  ([#4986](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4986))

* Fixed query sanitization so that MySQL/MariaDB double-quoted string
  literals (`"..."`, valid when `ANSI_QUOTES` is disabled) are correctly
  redacted.
  ([#4986](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4986))

## 1.19.0-beta.1

Released 2026-Sep-18

* Updated OpenTelemetry core component version(s) to `1.19.0`.
  ([#5240](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5240))

## 1.18.0-beta.1

Released 2026-Aug-21

* Fixed query sanitization so that a `)` inside a value or a comment in an
  `IN (...)` clause no longer causes the values which follow it to be left
  unsanitized.
  ([#4929](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4929))

* Fixed query sanitization so that literals are still redacted after the
  `db.query.summary` length limit is reached.
  ([#4929](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4929))

* Handle `CommandCanceled` to properly stop the `Activity`.
  ([#5015](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5015))

* Updated OpenTelemetry core component version(s) to `1.18.0`.
  ([#5022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/5022))

## 1.17.0-beta.1

Released 2026-Jul-17

* Assemblies are now digitally signed using cosign.
  ([#4637](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4637))

* Updated OpenTelemetry core component version(s) to `1.17.0`.
  ([#4773](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4773))

## 1.16.0-beta.1

Released 2026-Jun-24

* Fix SQL query text sanitization for malformed bracketed identifiers in `FROM`
  clauses to avoid leaking following literal values.
  ([#4317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4317))

* Fix SQL query text sanitization performance for malformed `FROM` clauses with
  repeated unterminated bracketed identifiers.
  ([#4339](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4339))

* Fix `db.query.parameter.<key>` attributes to always emit the value as a string.
  ([#4395](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4395))

* Fix `SqlConnectionDetails` to parse PostgreSQL data source URIs correctly.
  ([#4444](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4444))

* Updated OpenTelemetry core component version(s) to `1.16.0`.
  ([#4487](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4487))

## 1.15.1-beta.1

Released 2026-Apr-21

* Fix `IndexOutOfRangeException` when parsing SQL statements.
  ([#4139](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4139))

* Add instrumentation schema URL to traces when using either the old or new
  database Semantic Conventions, but not when both are used together.
  ([#4078](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4078))

* Updated OpenTelemetry core component version(s) to `1.15.3`.
  ([#4166](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/4166))

## 1.15.0-beta.1

Released 2026-Jan-21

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

* Updated OpenTelemetry core component version(s) to `1.15.0`.
  ([#3721](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3721))

## 1.14.0-beta.2

Released 2025-Nov-14

* Added `net10.0` and `net8.0` target frameworks.
  ([#3519](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3519))

## 1.14.0-beta.1

Released 2025-Nov-13

* Updated OpenTelemetry core component version(s) to `1.14.0`.
  ([#3403](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3403))

## 1.13.0-beta.2

Released 2025-Nov-03

* Fix diacritic identifier parsing hang and improve FROM clause parsing.
([#3368](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3368))

## 1.13.0-beta.1

Released 2025-Oct-22

* Added support for detecting Snowflake for the `db.system`/`db.system.name` attributes
  when using `EFCore.Snowflake`.
  ([#2980](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2980))

* Fix `db.system.name` values to follow new database semantic conventions when opted
  into using the `OTEL_SEMCONV_STABILITY_OPT_IN` environment variable.
  ([#3004](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3004))

* Add the `server.port` resource attribute when following the new database semantic
  conventions when opted into using the `OTEL_SEMCONV_STABILITY_OPT_IN` environment
  variable.
  ([#3011](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3011))

* Extend `db.system.name` values to identity additional providers related to Couchbase,
  DB2, MongoDB, MySQL, Oracle, PostgreSQL and SQLite.
  ([#3025](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3025))

* Add `db.query.parameter.<key>` attribute(s) to query spans if opted into using
  the `OTEL_DOTNET_EXPERIMENTAL_EFCORE_ENABLE_TRACE_DB_QUERY_PARAMETERS`
  environment variable.
  ([#3015](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3015),
  [#3081](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3081))

* Add the `db.query.summary` attribute and use it for the trace span name when opted
  into using the `OTEL_SEMCONV_STABILITY_OPT_IN` environment variable.
  ([#3022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3022))

* The `db.statement` and `db.query.text` attributes are now sanitized when using
  specific SQL-like EFCore providers.
  ([#3022](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3022))

* **Breaking change**: The `SetDbStatementForStoredProcedure` and
  `SetDbStatementForText` properties have been removed. Behaviors related to this
  option are now always enabled.
  ([#3072](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3072))

* **Breaking change**: `db.system.name` now only sets names that are explicitly
  defined in the Semantic Conventions for databases.
  ([#3075](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3075))

* Updated OpenTelemetry core component version(s) to `1.13.1`.
  ([#3218](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/3218))

## 1.12.0-beta.2

Released 2025-Jun-25

* Support use with `SqlClient` instrumentation.
  ([#2280](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2280),
   [#2829](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2829))

## 1.12.0-beta.1

Released 2025-May-05

* Updated OpenTelemetry core component version(s) to `1.12.0`.
  ([#2725](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2725))

## 1.11.0-beta.2

Released 2025-Mar-05

* Fixed attribute `db.system` for following providers:
  * `Devart.Data.SQLite.Entity.EFCore`,
  * `Devart.Data.MySql.Entity.EFCore`,
  * `Devart.Data.PostgreSql.Entity.EFCore`.
  ([#2571](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2571))

* Updated OpenTelemetry core component version(s) to `1.11.2`.
  ([#2582](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2582))

## 1.11.0-beta.1

Released 2025-Jan-27

* Attribute `db.system` reports `oracle` when
  `Devart.Data.Oracle.Entity.EFCore` is used a provider.
  ([#2465](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2465))

* Updated OpenTelemetry core component version(s) to `1.11.1`.
  ([#2477](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2477))

## 1.10.0-beta.1

Released 2024-Dec-09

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
  ([#2130](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2130))

* Updated OpenTelemetry core component version(s) to `1.10.0`.
  ([#2317](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2317))

* Trace instrumentation will now call the [Activity.SetStatus](https://learn.microsoft.com/dotnet/api/system.diagnostics.activity.setstatus)
  API instead of the deprecated OpenTelemetry API package extension when setting
  span status. For details see: [Setting Status](https://github.com/open-telemetry/opentelemetry-dotnet/blob/main/src/OpenTelemetry.Api/README.md#setting-status).
  ([#2358](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/2358))

## 1.0.0-beta.12

Released 2024-Jun-18

* Update `Microsoft.Extensions.Options` to `8.0.0`.
  ([#1830](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1830))

* Updated OpenTelemetry core component version(s) to `1.9.0`.
  ([#1888](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1888))

## 1.0.0-beta.11

Released 2024-Apr-05

* Update OpenTelemetry SDK version to `1.8.0`.
  ([#1635](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1635))

## 1.0.0-beta.10

Released 2024-Feb-07

* **Breaking Change**: Stop emitting `db.statement_type` attribute.
  This attribute never was part of the [semantic convention](https://github.com/open-telemetry/semantic-conventions/blob/v1.24.0/docs/database/database-spans.md#call-level-attributes).
  ([#1559](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1559))

* `ActivitySource.Version` is set to NuGet package version.
  ([#1624](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1624))

## 1.0.0-beta.9

Released 2024-Jan-03

* Update OpenTelemetry SDK version to `1.7.0`.
  ([#1486](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1486))

## 1.0.0-beta.8

Released 2023-Oct-24

* Added `Filter` public API on `EntityFrameworkInstrumentationOptions` to
  enable filtering of instrumentation.
  ([#1203](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1203))

* Updated OpenTelemetry SDK package version to 1.6.0
  ([#1344](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1344))

* Fix issue of multiple instances of OpenTelemetry-Instrumentation EventSource
  being created
  ([#1362](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1362))

## 1.0.0-beta.7

Released 2023-Jun-09

* Updated OpenTelemetry SDK package version to 1.5.0
  ([#1220](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1220))

## 1.0.0-beta.6

Released 2023-Mar-13

* Added overloads which accept a name to the `TracerProviderBuilder`
  `EntityFrameworkInstrumentationOptions` extension to allow for more fine-grained
  options management
   ([#1020](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1020))

## 1.0.0-beta.5

Released 2023-Feb-27

* Updated OpenTelemetry SDK package version to 1.4.0
  ([#1038](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/1038))

## 1.0.0-beta.4

Released 2023-Jan-25

* Updated OpenTelemetry SDK package version to 1.3.2
  ([#917](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/917))

* Update the `ActivitySource` name used to the assembly name:
`OpenTelemetry.Instrumentation.EntityFrameworkCore`
  ([#486](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/486))

* Removes `AddEntityFrameworkCoreInstrumentation` method with default configure
  parameter.
  ([#916](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/916))

* Added support to `EnrichWithIDbCommand`
  ([#868](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/868))

* Map missing dbs to db.system:
`OpenTelemetry.Instrumentation.EntityFrameworkCore`
  [#898](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/898)

## 1.0.0-beta.3

Released 2022-Mar-18

* Going forward the NuGet package will be
  [`OpenTelemetry.Instrumentation.EntityFrameworkCore`](https://www.nuget.org/packages/OpenTelemetry.Instrumentation.EntityFrameworkCore).
  Older versions will remain at
  [`OpenTelemetry.Contrib.Instrumentation.EntityFrameworkCore`](https://www.nuget.org/packages/OpenTelemetry.Contrib.Instrumentation.EntityFrameworkCore)
  ([#261](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/261))

  Migration:

  * In code update namespaces (eg `using
    OpenTelemetry.Contrib.Instrumentation.EntityFrameworkCore` -> `using
    OpenTelemetry.Instrumentation.EntityFrameworkCore`)

## 1.0.0-beta2

Released 2021-Jun-11

* EntityFrameworkCore instrumentation to depend on API and not SDK
  ([#121](https://github.com/open-telemetry/opentelemetry-dotnet-contrib/pull/121))

## 0.6.0-beta

Released 2020-Sep-29

* This is the first release of
  `OpenTelemetry.Contrib.Instrumentation.EntityFrameworkCore` package.

For more details, please refer to the [README](README.md).
