# SealForge Nginx Dockerfile
# TLS termination reverse proxy with certificate validation,
# runtime copy, and proxy header injection.
#
# Build: docker build -f deploy/nginx/Dockerfile .
# Runtime vars: SEALFORGE_PUBLIC_URL, SEALFORGE_MAX_UPLOAD_SIZE, etc.
# The active TLS certificate is derived from the managed store, not configured.

FROM nginx:alpine

# Install tools for cert validation, date parsing, and config templating
RUN apk add --no-cache \
    openssl \
    coreutils \
    gettext

# Copy entrypoint and the managed TLS store helper. The TUI runs the same
# helper inside this image, so it never needs a second image or Docker socket.
COPY deploy/nginx/entrypoint.sh /usr/local/bin/sealforge-entrypoint.sh
COPY deploy/nginx/sealforge-tls.sh /usr/local/bin/sealforge-tls.sh
RUN chmod +x /usr/local/bin/sealforge-entrypoint.sh /usr/local/bin/sealforge-tls.sh

# Copy nginx config template (rendered by entrypoint via envsubst)
COPY deploy/nginx/default.conf.template /etc/nginx/templates/default.conf.template

# Legal files: SealForge license/notices + third-party notices
RUN mkdir -p /usr/share/doc/sealforge
COPY LICENSE /usr/share/doc/sealforge/LICENSE
COPY NOTICE /usr/share/doc/sealforge/NOTICE
COPY THIRD_PARTY_NOTICES.md /usr/share/doc/sealforge/THIRD_PARTY_NOTICES.md

ENTRYPOINT ["/usr/local/bin/sealforge-entrypoint.sh"]
