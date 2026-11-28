# Task 1 report — official proxy and Compose contract

- Status: DONE_WITH_CONCERNS
- Code commit: `4d48fc9c47d668d5d4f3820f7faba5904078fa1e` — `build(nginx): run the official pinned proxy image [skip ci]`
- No build, test, lint, syntax, Compose runtime, Docker pull, deploy, database or live change was run.

## Image pin

`docker.io/library/nginx:1.30.8-alpine@sha256:8eb04fe3b385090e9aa02961f77398ad09b6bf33ab07f6669a5bb7acce22c0d3`

Registry metadata evidence (public read-only, no pull):

- `docker buildx imagetools inspect docker.io/library/nginx:1.30.8-alpine` reported media type `application/vnd.oci.image.index.v1+json` and the index digest above.
- `stable-alpine` resolved to the same index digest and its `org.opencontainers.image.version` annotation is `1.30.8-alpine` (created 2026-11-23).
- Registry `HEAD` for `1.30.8-alpine` returned HTTP 200 with `docker-content-digest: sha256:8eb04fe3b385090e9aa02961f77398ad09b6bf33ab07f6669a5bb7acce22c0d3`; `1.30.9-alpine` returned HTTP 404.
- Observed platforms: `linux/amd64` (`sha256:0616b208d25086f7a903e993626c56193787307fec4423bf7d3ce77194d2b1c5`), `linux/arm64/v8` (`sha256:4bd7abff67b3541b9f2ff905196b1f29d204c167c238af6f05f49f2fb061788f`), plus `linux/arm/v6`, `linux/arm/v7`, `linux/386`, `linux/ppc64le`, `linux/riscv64` and `linux/s390x`.

## What changed

- `docker-compose.yml`: nginx now uses the single official image pin above. Removed the custom build, entrypoint/command, TLS environment, `nginx-local-certs` volume and `/run/nginx-certs` tmpfs. Added the two required read-only binds (`./deploy/nginx/conf.d` to `/etc/nginx/conf.d`, `./tls/active` to `/etc/nginx/sealforge-tls`) with `bind.create_host_path: false`. Kept service name, port mapping, `depends_on`, network address `172.30.0.2`, restart policy and logging.
- `docker-compose.prod.yml`: removed the nginx override and the nginx digest input/comment. Web and worker release digests remain fail-closed.
- `deploy/nginx/conf.d/default.conf`: one static server block, `listen 443 ssl`, TLS 1.2/1.3, existing security headers and HSTS, exact `include /etc/nginx/sealforge-tls/instance.conf;`, store certificate paths, original timeouts/body buffering/WebSocket settings, `Host $http_host` and replacement `X-Forwarded-*` headers. All `X-SealForge-Tls-*` headers are gone.
- Deleted `deploy/nginx/Dockerfile`, `deploy/nginx/entrypoint.sh`, `deploy/nginx/default.conf` and `deploy/nginx/default.conf.template`; kept `deploy/nginx/sealforge-tls.sh` for task 2.
- `.gitignore` and `.dockerignore`: added `/tls/` and `**/tls/`; existing secret ignores unchanged.
- `tests/ci/verify-compose-usb.py`: checks all four base/prod/USB combinations for the same official pin, both exact read-only binds with `create_host_path: false`, the HTTPS port, the Web trusted proxy address and no unexpected TLS mount. Nginx digest removed from production required inputs and fixture environment.

## Concerns

- No runtime verification was allowed. The static config depends on task 2 generating `tls/active/instance.conf` before nginx starts; a missing file fails nginx closed.
- Out-of-scope consumers still reference the removed proxy/store and nginx digest: TUI, `.env.example`, backup script, production image preflight, docs, `tests/SealForge.Tests/UploadSizeTests.cs` and `DeploymentAndDocsTests.cs`. Tasks 3, 5, 6 and 7 must update them.
- `deploy/nginx/sealforge-tls.sh` still describes the old store and template paths; task 2 replaces it.
