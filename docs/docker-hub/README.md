# SealForge on Docker Hub

Copy the short description and the matching README into each Docker Hub
repository before publishing the release images.

| Repository | Short description |
|------------|-------------------|
| [`sealforge/web`](web.md) | SealForge web application and REST API for PKCS#11 code signing |
| [`sealforge/worker-jsign`](worker-jsign.md) | SealForge signing worker: Jsign, OpenSC and PKCS#11 token access |
| [`sealforge/nginx`](nginx.md) | SealForge TLS reverse proxy for the web application |

The three images are published together for one release tag and are not
interchangeable. Deployment always pins the release tag and the SHA-256 index
digest recorded in the protected release register.

## Shared links

- Website: <https://semihkiroglu.github.io/sealforge-site/>
- Project home: <https://github.com/SealForgeProject>

## Before publication

- Add the direct public source-code URL here and in every README once the
  source repository is publicly reachable; do not publish an unreachable link.
- Use `getsealforge.com` only after its DNS/TLS configuration serves the site
  over HTTPS with a valid certificate.
