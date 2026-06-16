SealForge Software Bill of Materials (SBOM)
============================================
Version: V1.0.0
Generated: June 2026

This document lists all third-party components used in SealForge V1.0.0
worker and web container images.

=== Runtime Dependencies (Direct) ===

1. Jsign 6.0
   - Purpose: Code signing and verification tool
   - License: Apache License 2.0
   - Source: https://github.com/ebourg/jsign
   - Copyright: Emmanuel Bourg and contributors
   - CPE: cpe:2.3:a:ebourg:jsign:6.0:*:*:*:*:*:*:*

2. .NET Runtime 10.0.x
   - Purpose: Application runtime for all SealForge components
   - License: MIT
   - Source: https://github.com/dotnet/runtime
   - Copyright: .NET Foundation and contributors

3. ASP.NET Core 10.0.x
   - Purpose: Web framework for SealForge.Web (REST API + Admin UI)
   - License: MIT
   - Source: https://github.com/dotnet/aspnetcore
   - Copyright: .NET Foundation and contributors

4. Entity Framework Core 10.0.0
   - Purpose: ORM for PostgreSQL data access
   - License: MIT
   - Source: https://github.com/dotnet/efcore
   - Copyright: .NET Foundation and contributors

5. Npgsql 10.0.3
   - Purpose: PostgreSQL ADO.NET provider
   - License: PostgreSQL License
   - Source: https://github.com/npgsql/npgsql
   - Copyright: The Npgsql Development Team

6. Npgsql.EntityFrameworkCore.PostgreSQL 10.0.2
   - Purpose: EF Core provider for PostgreSQL
   - License: PostgreSQL License
   - Source: https://github.com/npgsql/efcore.pg
   - Copyright: The Npgsql Development Team

7. OpenJDK 17 JRE (headless)
   - Purpose: Java runtime required by Jsign
   - License: GPLv2+CE
   - Source: https://openjdk.org/
   - Copyright: Oracle Corporation and/or its affiliates

=== Runtime Dependencies (Transitive from NuGet) ===

8. Microsoft.Extensions.* (10.0.x family)
   - Dependency Injection, Logging, Configuration, Hosting
   - License: MIT

9. Microsoft.AspNetCore.* (10.0.x family)
   - Blazor Server, Authentication, Authorization
   - License: MIT

=== Infrastructure Dependencies ===

10. PostgreSQL 16 (Docker image: postgres:16-alpine)
    - Purpose: Database for job/audit/user/config storage
    - License: PostgreSQL License
    - Source: https://www.postgresql.org/

11. Nginx (Docker image: nginx:alpine)
    - Purpose: Reverse proxy / HTTPS termination
    - License: 2-Clause BSD
    - Source: https://nginx.org/

=== Test Dependencies (Not in Production Images) ===

12. xUnit.net 2.9.2
    - License: Apache 2.0

13. Microsoft.NET.Test.Sdk 17.12.0
    - License: MIT

14. coverlet.collector 6.0.2
    - License: MIT

15. Microsoft.EntityFrameworkCore.InMemory 10.0.0
    - License: MIT

=== Notes ===

- SafeNet/Thales PKCS#11 middleware is NOT bundled. Deployers provide it.
- Microsoft SignTool is NOT included (Linux-only worker).
- osslsigncode is NOT included in V1.
- Java runtime is included only in the worker image, not in the web image.
- Runtime dependencies listed above may have their own transitive dependencies
  not explicitly enumerated here. See individual component documentation for
  complete dependency trees.
