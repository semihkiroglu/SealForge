# SealForge Worker Dockerfile
# Build and runtime for the Jsign-based signing worker.
# Bundles Jsign with version pinning.
# Does NOT bundle any vendor PKCS#11 middleware — deployers mount theirs.
#
# Hardening (SEC-REVIEW):
#   - Explicit APP_UID contract (ARG + ENV), independent of the base image.
#   - Runtime image runs as USER $APP_UID (non-root, default 1654) — the
#     trust-CA import that needs root moved to import-trust.sh, executed by
#     the dedicated init container (see docker-compose.yml).
#   - The worker entrypoint is a plain `dotnet` launch; no root anywhere.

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

# ── Explicit non-root UID contract (SEC-REVIEW P0-1) ─────────
# The base image happens to ship APP_UID=1654 today; declare it ourselves so
# a base-image change cannot silently flip the worker back to root.
ARG SEALFORGE_APP_UID=1654
ENV APP_UID=${SEALFORGE_APP_UID}

# Install runtime dependencies for Jsign, Authenticode verification, and
# PKCS#11 token diagnostics. pcscd only recommends libccid; because this image
# uses --no-install-recommends, install libccid explicitly for compatible CCID
# reader support in the dedicated pcscd sidecar.
RUN apt-get update && apt-get install -y --no-install-recommends \
    openjdk-17-jre-headless \
    curl \
    ca-certificates \
    osslsigncode \
    opensc \
    opensc-pkcs11 \
    libccid \
    pcscd \
    && rm -rf /var/lib/apt/lists/*

# OpenSC 0.27 (Ubuntu resolute) — SafeNet eToken 5110 JC / IDPrime 940 ATR
# recognition. The noble package (0.25.0~rc1) reports "token not recognized"
# for those tokens; 0.27.0~rc1 identifies them (verified Aug 2026).
# Pinned to the resolute suite only; everything else stays on noble.
RUN echo "deb http://archive.ubuntu.com/ubuntu resolute universe" > /etc/apt/sources.list.d/resolute.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends -t resolute opensc opensc-pkcs11 \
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

# Legal files: SealForge license/notices + upstream Jsign license text.
# Third-party component licenses are documented in THIRD_PARTY_NOTICES.md;
# OS package licenses ship with the distribution under /usr/share/doc/<pkg>/.
RUN mkdir -p /usr/share/doc/sealforge/jsign
COPY LICENSE /usr/share/doc/sealforge/LICENSE
COPY NOTICE /usr/share/doc/sealforge/NOTICE
COPY THIRD_PARTY_NOTICES.md /usr/share/doc/sealforge/THIRD_PARTY_NOTICES.md
COPY deploy/docker/worker/jsign-LICENSE.txt /usr/share/doc/sealforge/jsign/LICENSE.txt

# Trust-CA import script — runs as root ONLY in the dedicated init container
# (compose overrides user + command); the worker itself never runs it.
COPY deploy/docker/worker/import-trust.sh /usr/local/bin/sealforge-import-trust.sh
RUN chmod +x /usr/local/bin/sealforge-import-trust.sh

# One-shot secret bootstrap script — runs as root ONLY in the dedicated
# sealforge-secret-init container; provisions the shared app-secrets volume
# (internal API secret + SecretProtector key) before Web/worker start.
COPY deploy/docker/worker/sealforge-bootstrap-secrets.sh /usr/local/bin/sealforge-bootstrap-secrets.sh
RUN chmod +x /usr/local/bin/sealforge-bootstrap-secrets.sh

# Create worker-owned writable directories for artifacts and the encrypted PIN
# blob. The compose named volume inherits this UID/GID on first mount.
RUN mkdir -p /var/lib/sealforge/artifacts /var/lib/sealforge/pin \
    && chown $APP_UID:$APP_UID /var/lib/sealforge/artifacts /var/lib/sealforge/pin

WORKDIR /app
COPY --from=build /app/publish .

# Port 8081 is the internal worker status API; compose exposes it only on the
# private SealForge network and does not publish it to the host.
EXPOSE 8081

# Non-root worker process (SEC-REVIEW P2-1): root is never started by this image.
USER $APP_UID
ENTRYPOINT ["dotnet", "SealForge.Worker.Jsign.dll"]
