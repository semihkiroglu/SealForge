# SealForge Worker Dockerfile
# Build and runtime for the Jsign-based signing worker.
# Bundles Jsign with version pinning.
# Does NOT bundle SafeNet/Thales middleware — deployers mount it.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy project files and restore
COPY src/SealForge.Domain/SealForge.Domain.csproj src/SealForge.Domain/
COPY src/SealForge.Application/SealForge.Application.csproj src/SealForge.Application/
COPY src/SealForge.Infrastructure/SealForge.Infrastructure.csproj src/SealForge.Infrastructure/
COPY src/SealForge.Worker.Jsign/SealForge.Worker.Jsign.csproj src/SealForge.Worker.Jsign/
RUN dotnet restore src/SealForge.Worker.Jsign/SealForge.Worker.Jsign.csproj

# Copy source and build
COPY . .
RUN dotnet publish src/SealForge.Worker.Jsign/SealForge.Worker.Jsign.csproj -c Release -o /app/publish

# Runtime image. The SDK is required for `dotnet nuget verify --all`.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS runtime

# Install runtime dependencies for Jsign, Authenticode verification, and PKCS#11 token diagnostics
RUN apt-get update && apt-get install -y --no-install-recommends \
    openjdk-17-jre-headless \
    curl \
    ca-certificates \
    osslsigncode \
    opensc \
    opensc-pkcs11 \
    pcscd \
    && rm -rf /var/lib/apt/lists/*

# Jsign version pinning — see https://github.com/ebourg/jsign/releases
ARG JSIGN_VERSION=7.5
ARG JSIGN_SHA256=602a51c3545a6dc4fb99bd2ea7152b26d1345916d0c93ddfbd5936cb735af91c

RUN curl -fsSL -o /usr/local/bin/jsign.jar \
    "https://github.com/ebourg/jsign/releases/download/${JSIGN_VERSION}/jsign-${JSIGN_VERSION}.jar" \
    && echo "${JSIGN_SHA256}  /usr/local/bin/jsign.jar" | sha256sum -c - \
    && chmod 755 /usr/local/bin/jsign.jar

# Create Jsign wrapper script
RUN printf '#!/bin/sh\nexec java -jar /usr/local/bin/jsign.jar "$@"\n' > /usr/local/bin/jsign \
    && chmod +x /usr/local/bin/jsign

# License notice placeholder for third-party notices
RUN mkdir -p /usr/share/doc/sealforge
COPY deploy/docker/worker/NOTICE.txt /usr/share/doc/sealforge/NOTICE.txt

# Copy entrypoint for trust certificate import (runs as root, drops to APP_UID)
COPY deploy/docker/worker/entrypoint.sh /usr/local/bin/sealforge-entrypoint.sh
RUN chmod +x /usr/local/bin/sealforge-entrypoint.sh

# Create artifacts directory (writable by non-root user, for worker storage)
RUN mkdir -p /var/lib/sealforge/artifacts && chown $APP_UID:$APP_UID /var/lib/sealforge/artifacts

WORKDIR /app
COPY --from=build /app/publish .

# Port 8081 is the internal worker status API; compose exposes it only on the
# private SealForge network and does not publish it to the host.
EXPOSE 8081
# Entrypoint runs as root for trust cert import, then drops to APP_UID
ENTRYPOINT ["/usr/local/bin/sealforge-entrypoint.sh"]
