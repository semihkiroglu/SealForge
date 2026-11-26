# SealForge Nginx

SealForge TLS reverse proxy for the web application.

## Overview

This image provides the public HTTPS entry point for a SealForge deployment.
It terminates TLS, validates the configured certificate and key before startup,
and proxies requests to the SealForge web application on the private Compose
network.

Certificate validation is fail-closed: a missing file, an unparsable
certificate or key, a mismatched key pair, an expired certificate, or a missing
SAN match prevents nginx from starting.

## What this image does

- Publishes the host port specified by `SEALFORGE_HTTPS_PORT` (default `443`,
  range 1–65535 in TUI) mapped to container port `443`. This is the only
  public-facing SealForge service.
- Copies the validated certificate and key into a tmpfs runtime directory and
  serves from those copies; changes to the mounted input files require a
  container restart.
- Injects public TLS metadata headers for the web application and does not
  expose the TLS private key to the web or worker containers.
- Supports operator-provided certificates from a public or internal CA, plus an
  explicit `local-self-signed` mode for development and lab use only.

## Version and platform policy

- Tags follow `vMAJOR.MINOR.PATCH[-prerelease]`.
- Prerelease tags never update `latest`. Stable releases may publish `latest`;
  production deployments never use it.
- Production references pin both the release tag and the SHA-256 index digest,
  for example `docker.io/sealforge/nginx:<version>@sha256:<digest>`.
- Release image indexes include `linux/amd64` and `linux/arm64`. Deploy the
  platform that the release register records for the selected tag; the
  preflight rejects a host whose platform is not in that index. The mounted
  PKCS#11 module must match the host architecture.

## Relationship to the other SealForge images

This image is one of three images published for a release:

| Image | Role |
|-------|------|
| `docker.io/sealforge/web` | Web application and REST API |
| `docker.io/sealforge/worker-jsign` | Signing worker and token access |
| `docker.io/sealforge/nginx` | This image: TLS reverse proxy and public entry point |

All three must come from the same release tag. The proxy routes to the web
image; the web image orchestrates the signing worker.

## Security and license

Only this container mounts the TLS certificate and private key. The web and
worker containers receive public certificate metadata through trusted proxy
headers and never access the private key. The image does not embed certificates,
private keys, or registry credentials.

SealForge is licensed under the Apache License 2.0. Third-party notices are
included in the image at `/usr/share/doc/sealforge/`.

## Links

- Website: <https://getsealforge.com>
- Project home: <https://github.com/SealForgeProject>
- Application source: <https://github.com/SealForgeProject/sealforge>
- Website source: <https://github.com/SealForgeProject/site>
- Docker Hub: <https://hub.docker.com/u/sealforge>
- Deployment guide: <https://github.com/SealForgeProject/sealforge/blob/main/docs/deployment-docker-compose.md>
