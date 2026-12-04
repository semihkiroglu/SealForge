# Installation

The SealForge TUI is the single installer and deployment manager. It installs,
configures, updates, inspects and uninstalls the Docker Compose stack.

## System requirements

- Linux `x86_64` or `arm64` with Docker Engine 24+ and Compose 2.24.4+.
- RAM: minimum **4 GB** for the default 1 GiB upload limit; recommended
  **8 GB**. Add at least 1 GB minimum (2 GB recommended) for every additional
  1 GiB of upload limit.
- Free storage for the uploaded artifact, processing workspace and signed
  output. Processing needs roughly twice the artifact size plus overhead.
- The signing service is memory-capped and does not swap. An exceeded limit
  interrupts the job; the worker recovers or closes it on restart. The TUI
  derives the cap from the upload limit and raises it when the upload limit
  grows.

## Quick install

This selects the latest published GitHub Release, including prereleases, and
starts that release's TUI bootstrap:

```bash
python3 -c 'import json,urllib.request; r=json.load(urllib.request.urlopen("https://api.github.com/repos/SealForgeProject/sealforge/releases?per_page=100")); x=next(v for v in r if not v.get("draft") and v.get("published_at")); print(next(a["browser_download_url"] for a in x["assets"] if a["name"]=="bootstrap.sh"))' \
  | while IFS= read -r url; do curl -fsSL "$url"; done \
  | sudo bash
```

The bootstrap downloads the same latest release's source bundle, verifies its
minisign-signed manifest and every bundled file, then opens the TUI. It does not
clone or execute the moving `main` branch. The TUI needs an interactive Linux
terminal (SSH must use `-t`).

### Recommended bootstrap hash check

For an additional check on the bootstrap before executing it, resolve the
latest release's tag and compare the downloaded file with the independently
recorded SHA-256 from the release operator:

```bash
release_tag="$(python3 -c 'import json,urllib.request; r=json.load(urllib.request.urlopen("https://api.github.com/repos/SealForgeProject/sealforge/releases?per_page=100")); print(next(v["tag_name"] for v in r if not v.get("draft") and v.get("published_at")))')"
curl -fsSL "https://github.com/SealForgeProject/sealforge/releases/download/${release_tag}/bootstrap.sh" -o bootstrap.sh
printf '%s  %s\n' '<bootstrap SHA-256 from the independent release record>' bootstrap.sh | sha256sum --check --strict
sudo bash ./bootstrap.sh
```

The signed manifest protects the downloaded release bundle after bootstrap
starts. The optional bootstrap hash check protects the first script itself;
the expected value must come from a channel independent of that download.

## What the TUI configures

The wizard supports local source builds or digest-pinned Docker Hub images,
generated database credentials, the public URL, an optional PEM certificate
(or a generated self-signed one), USB token access and hotplug, and deployment
settings. USB hotplug requires host `systemd` and `udev`. HTTPS is always
enabled. The TUI initializes the host TLS store before the first start and
prepares its generated Nginx configuration before every start or restore. A TUI
deployment can replace the certificate at any time from the **TLS certificate**
menu, including a CSR flow for an external CA; clients must trust the issuing
CA, and that trust is the operator's responsibility.

The proxy is the stock Docker Official Nginx image pinned by tag and index
digest in the base Compose file. The Docker Hub release path requires only the
Web and Worker image digests from the protected release register; the official
Nginx pin is updated through a new verified release bundle or installer.

After the stack starts, complete administrator setup, configure the PKCS#11
provider and timestamp authority, enroll the token and certificates, then
grant a Signing Permission. See the [TUI guide](tui-installer.md), [deployment
guide](deployment-docker-compose.md), and [operations guide](operations.md).

## Manual Docker Compose

Manual Compose is available for operators who do not want the TUI. Prepare a
trusted release bundle or checkout, run the host TLS helper's explicit `init`
once, configure production credentials, run `prepare`, then use the
[Docker Compose deployment guide](deployment-docker-compose.md).
The production overlay requires a release tag and the Web and Worker image
digests; the official Nginx image stays pinned in the base Compose file. The
USB overlay enables physical token access.
