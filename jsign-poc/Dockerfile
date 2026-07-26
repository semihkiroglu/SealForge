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

# OpenSC PKCS#11 module path
RUN mkdir -p /usr/local/lib && \
    ln -s /usr/lib/aarch64-linux-gnu/pkcs11/opensc-pkcs11.so /usr/local/lib/libeToken.so && \
    ln -s /usr/lib/aarch64-linux-gnu/pkcs11/opensc-pkcs11.so /usr/local/lib/libeTPkcs11.so
COPY pkcs11.cfg /opt/pkcs11.cfg
COPY test-sign.sh /opt/test-sign.sh
RUN chmod +x /opt/test-sign.sh

WORKDIR /work

# Default: run test-sign.sh. Override with "bash" for debugging.
CMD ["/opt/test-sign.sh"]
