# SealForge Nginx Dockerfile
# TLS termination reverse proxy with certificate validation,
# runtime copy, and proxy header injection.
#
# Build: docker build -f deploy/nginx/Dockerfile .
# Runtime vars: SEALFORGE_TLS_MODE, SEALFORGE_PUBLIC_URL, etc.

FROM nginx:alpine

# Install tools for cert validation, date parsing, and config templating
RUN apk add --no-cache \
    openssl \
    coreutils \
    gettext

# Copy entrypoint script
COPY deploy/nginx/entrypoint.sh /usr/local/bin/sealforge-entrypoint.sh
RUN chmod +x /usr/local/bin/sealforge-entrypoint.sh

# Copy nginx config template (rendered by entrypoint via envsubst)
COPY deploy/nginx/default.conf.template /etc/nginx/templates/default.conf.template

ENTRYPOINT ["/usr/local/bin/sealforge-entrypoint.sh"]
