# Third-party notices

TaskFlow is licensed under the MIT License (see [LICENSE](LICENSE)). It uses the third-party
components listed below, each under its own license. NuGet packages are not stored in this repository;
they are downloaded by `dotnet restore` and keep their own license files. The only third-party code
committed here is the SignalR JavaScript client in `src/TaskFlow.API/wwwroot/lib/signalr`.

## Hangfire (LGPL-3.0)

| Package | Version | License |
| --- | --- | --- |
| Hangfire.Core, Hangfire.AspNetCore (and Hangfire.NetCore) | 1.8.14 | LGPL-3.0-or-later (or a commercial license) |
| Hangfire.PostgreSql | 1.20.9 | LGPL-3.0 |

Copyright © 2013-2024 Hangfire OÜ. Hangfire.PostgreSql: copyright © 2014-2022 Frank Hommers and
contributors.

TaskFlow uses these libraries unmodified, as separate assemblies referenced through NuGet and loaded at
run time (dynamic linking). TaskFlow's own code is not a derivative of Hangfire and stays under the MIT
License. Anyone who receives a build of TaskFlow may replace the Hangfire assemblies with other
versions, including modified ones, by changing the package versions in `Directory.Packages.props` and
rebuilding, or by replacing the DLLs next to the application. The license texts are included in the
NuGet packages (`COPYING`, `COPYING.LESSER`) and at <https://www.gnu.org/licenses/lgpl-3.0.html>.
Source code: <https://github.com/HangfireIO/Hangfire> and
<https://github.com/hangfire-postgres/Hangfire.PostgreSql>.

## SignalR JavaScript client (MIT)

`src/TaskFlow.API/wwwroot/lib/signalr/signalr.min.js` is the unmodified browser build of
`@microsoft/signalr` 8.0.7. Copyright (c) .NET Foundation and Contributors. MIT License; the full text is
in [`src/TaskFlow.API/wwwroot/lib/signalr/LICENSE.txt`](src/TaskFlow.API/wwwroot/lib/signalr/LICENSE.txt).
Source: <https://github.com/dotnet/aspnetcore/tree/main/src/SignalR/clients/ts>.

## Other packages used by the application

| Package | License | Copyright / authors |
| --- | --- | --- |
| Microsoft.AspNetCore.*, Microsoft.EntityFrameworkCore.*, Microsoft.Extensions.*, System.Text.Json | MIT | .NET Foundation and Contributors |
| System.IdentityModel.Tokens.Jwt | MIT | Microsoft |
| Npgsql, Npgsql.EntityFrameworkCore.PostgreSQL | PostgreSQL License | The Npgsql Development Team |
| EFCore.NamingConventions | Apache-2.0 | Shay Rojansky |
| StackExchange.Redis, Pipelines.Sockets.Unofficial | MIT | Stack Exchange, Inc., Marc Gravell, Nick Craver |
| AspNetCore.HealthChecks.NpgSql, AspNetCore.HealthChecks.Redis | Apache-2.0 | Xabaril Contributors |
| BCrypt.Net-Next | MIT | Chris McKee, Ryan D. Emerl, Damien Miller |
| FluentValidation, FluentValidation.DependencyInjectionExtensions | Apache-2.0 | Jeremy Skinner |
| Serilog, Serilog.AspNetCore and sinks | Apache-2.0 | Serilog Contributors |
| Swashbuckle.AspNetCore (includes Swagger UI) | MIT (Swagger UI: Apache-2.0) | domaindrivendev; SmartBear Software |
| Newtonsoft.Json | MIT | James Newton-King |
| Dapper (via Hangfire.PostgreSql) | Apache-2.0 | Sam Saffron, Marc Gravell, Nick Craver |

## Packages used only by the tests

| Package | License |
| --- | --- |
| xunit, xunit.runner.visualstudio | Apache-2.0 |
| Xunit.SkippableFact | MS-PL |
| FluentAssertions | Apache-2.0 |
| NSubstitute | BSD-3-Clause |
| Testcontainers, Testcontainers.PostgreSql | MIT |
| Microsoft.NET.Test.Sdk, Microsoft.AspNetCore.Mvc.Testing, Microsoft.AspNetCore.SignalR.Client, Microsoft.EntityFrameworkCore.InMemory, Microsoft.Extensions.TimeProvider.Testing | MIT |
| coverlet.collector | MIT |

## Container images (docker-compose, Dockerfile)

`postgres:16-alpine` (PostgreSQL License), `redis:7-alpine` (Redis up to 7.2: BSD-3-Clause; 7.4 and later: RSALv2 or SSPLv1) and
the `mcr.microsoft.com/dotnet` SDK and ASP.NET runtime images (MIT, plus the licenses of their OS
packages). They are pulled at build or run time and are not part of this repository.
