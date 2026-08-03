FROM eclipse-temurin:17-jre AS base
LABEL description="Jsign + SafeNet eToken 5110 POC (arm64)"

ARG JAR_URL=https://github.com/ebourg/jsign/releases/download/7.4/jsign-7.4.jar

# Install PC/SC + OpenSC PKCS#11 module
RUN apt-get update && apt-get install -y --no-install-recommends \
    pcscd \
    libccid \
    opensc \
    opensc-pkcs11 \
    osslsigncode \
    ca-certificates \
    curl \
    && rm -rf /var/lib/apt/lists/*

# Download Jsign JAR
RUN curl -fsSL -o /opt/jsign.jar "${JAR_URL}"

# OpenSC PKCS#11 module path (aarch64-native; POC uses OpenSC, not the
# vendor Thales SAC — SealForge itself is PKCS#11-agnostic and the user
# supplies the module in production)
RUN mkdir -p /usr/local/lib
COPY pkcs11.cfg /opt/pkcs11.cfg
COPY test-sign.sh /opt/test-sign.sh
RUN chmod +x /opt/test-sign.sh

WORKDIR /work

# Default: run test-sign.sh. Override with "bash" for debugging.
CMD ["/opt/test-sign.sh"]
