# Semantic Conventions for OpenTelemetry .NET

This project contains the generated code for the [Semantic Conventions](https://github.com/open-telemetry/semantic-conventions)
defined by the OpenTelemetry specification.

## Installation

```shell
dotnet add package OpenTelemetry.SemanticConventions --prerelease
```

## Generating the files

This project uses
[Weaver](https://github.com/open-telemetry/weaver).
The folder `scripts` at the top level of the project contains the template
and the script files used in the process.

To generate the code files, run:

```shell
./scripts/generate.sh
```

Or, with PowerShell:

```shell
./scripts/generate.ps1
```

To verify the files, start Docker and run `bash ./scripts/verify.sh` from this
project directory. The script checks that both generators pin the same versions
and regenerates the files in a temporary directory. If the output differs from
the checked-in `Attributes`, it prints a diff and exits with a nonzero status
without modifying the checkout.

On Linux, `generate.sh` runs Weaver with the invoking user's UID and GID so it
can write to the mounted output directory. When run as root, it keeps the
image's default user.

## References

* [OpenTelemetry Project](https://opentelemetry.io/)
* [Semantic Conventions](https://github.com/open-telemetry/semantic-conventions)
* [Weaver](https://github.com/open-telemetry/weaver)
