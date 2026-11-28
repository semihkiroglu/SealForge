#!/usr/bin/env python3
"""SealForge host-managed TLS certificate store.

The deployment directory owns one store:

    tls/active/{fullchain.pem,key.pem,instance.conf[,ca.pem]}
    tls/pending/{key.pem,request.csr}
    tls/previous/{fullchain.pem,key.pem[,instance.conf][,ca.pem]}
    tls/.lock

Nginx mounts only tls/active.  The helper never copies private keys outside
the private store for validation and never prints key material.

This program is intentionally limited to the Python standard library and the
host openssl command.  It has no daemon and no migration path.
"""

from __future__ import annotations

import argparse
import base64
import binascii
import contextlib
import datetime
import email.utils
import fcntl
import hashlib
import http.client
import ipaddress
import json
import os
import re
import shutil
import socket
import ssl
import stat
import subprocess
import sys
import tempfile
import time
from pathlib import Path
from urllib.parse import urlsplit

DEFAULT_PUBLIC_URL = "https://sealforge.example.com"
DEFAULT_HTTPS_PORT = 443
DEFAULT_UPLOAD_MIB = 1024
DEFAULT_PROJECT_NAME = "sealforge"
NGINX_UPLOAD_EXTRA_MIB = 5
MAX_INPUT_BYTES = 1024 * 1024
MAX_ENV_BYTES = 1024 * 1024
MAX_CONF_BYTES = 4096
PROBE_ATTEMPTS = 30
PROBE_DELAY_SECONDS = 1.0
COMPOSE_TIMEOUT_SECONDS = 180
DOCKER_TIMEOUT_SECONDS = 30
OPENSSL_TIMEOUT_SECONDS = 30

RELEVANT_ENV_KEYS = {
    "SEALFORGE_PUBLIC_URL",
    "SEALFORGE_HTTPS_PORT",
    "SEALFORGE_MAX_UPLOAD_SIZE",
    "PKCS11_DIR",
    "TRUST_DIR",
}

COMPOSE_SCRUB_KEYS = (
    "COMPOSE_FILE",
    "COMPOSE_PROJECT_NAME",
    "COMPOSE_PROFILES",
    "COMPOSE_ENV_FILES",
    "COMPOSE_PATH_SEPARATOR",
    "DOCKER_HOST",
    "DOCKER_CONTEXT",
    "DOCKER_TLS_VERIFY",
    "DOCKER_CERT_PATH",
)

STORE_ROOT_ENTRIES = {"active", "pending", "previous", ".lock"}
RECOVERY_PREFIXES = (
    ".stage-",
    ".failed-",
    ".previous-old-",
    ".pending-old-",
    ".rollback-current-",
)
ACTIVE_ENTRIES = {"fullchain.pem", "key.pem", "instance.conf", "ca.pem"}
PENDING_ENTRIES = {"key.pem", "request.csr"}

DNS_LABEL_RE = re.compile(r"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")
PROJECT_RE = re.compile(r"^[a-z0-9][a-z0-9_-]{0,62}$")
PEM_BLOCK_RE = re.compile(
    rb"-----BEGIN ([A-Z0-9 ]+)-----\s*(.*?)\s*-----END \1-----", re.DOTALL
)
ENV_LINE_RE = re.compile(r"^([A-Za-z_][A-Za-z0-9_]*)\s*=(.*)$")
SAN_LINE_RE = re.compile(
    r"X509v3 Subject Alternative Name:(?: critical)?\s*\n((?:[ \t]+[^\n]*(?:\n|$))+)"
)
EKU_LINE_RE = re.compile(
    r"X509v3 Extended Key Usage:(?: critical)?\s*\n([^\n]+)"
)
BASIC_CONSTRAINTS_RE = re.compile(
    r"X509v3 Basic Constraints:(?: critical)?\s*\n([^\n]+)"
)
KEY_USAGE_RE = re.compile(r"X509v3 Key Usage:(?: critical)?\s*\n([^\n]+)")


class TlsError(Exception):
    """A user-facing failure with no key material in the message."""


class Settings:
    def __init__(
        self,
        directory,
        public_url,
        host,
        is_ip,
        server_name,
        host_header,
        url_port,
        https_port,
        upload_mib,
        project,
        source,
        usb,
    ):
        self.directory = Path(directory)
        self.public_url = public_url
        self.host = host
        self.is_ip = is_ip
        self.server_name = server_name
        self.host_header = host_header
        self.url_port = url_port
        self.https_port = https_port
        self.upload_mib = upload_mib
        self.project = project
        self.source = source
        self.usb = usb
        self.store_root = self.directory / "tls"
        self.active = self.store_root / "active"
        self.pending = self.store_root / "pending"
        self.previous = self.store_root / "previous"
        self.lock = self.store_root / ".lock"

    @property
    def nginx_upload_mib(self):
        return self.upload_mib + NGINX_UPLOAD_EXTRA_MIB

    @property
    def compose_files(self):
        files = [self.directory / "docker-compose.yml"]
        if self.source == "hub":
            files.append(self.directory / "docker-compose.prod.yml")
        if self.usb:
            files.append(self.directory / "docker-compose.usb.yml")
        return files


class SavedConfig:
    def __init__(self, host, is_ip, server_name, nginx_upload_mib):
        self.host = host
        self.is_ip = is_ip
        self.server_name = server_name
        self.nginx_upload_mib = nginx_upload_mib
        self.upload_mib = nginx_upload_mib - NGINX_UPLOAD_EXTRA_MIB


class CertInfo:
    def __init__(self, pem, subject, issuer, not_before, not_after, san_text,
                 eku_text, basic_constraints_text, key_usage_text):
        self.pem = pem
        self.subject = subject
        self.issuer = issuer
        self.not_before = not_before
        self.not_after = not_after
        self.san_text = san_text
        self.eku_text = eku_text
        self.basic_constraints_text = basic_constraints_text
        self.key_usage_text = key_usage_text
        self.der = _cert_der(pem)
        self.fingerprint = hashlib.sha256(self.der).hexdigest().upper()


class PairValidation:
    def __init__(self, leaf_pem, chain_pem, leaf_der, info, trust, ca_pem):
        self.leaf_pem = leaf_pem
        self.chain_pem = chain_pem
        self.leaf_der = leaf_der
        self.info = info
        self.trust = trust
        self.ca_pem = ca_pem


def _error(message):
    raise TlsError(message)


def _sanitize_output(data):
    """Remove environment-like assignments from external command output."""
    if data is None:
        return ""
    if isinstance(data, bytes):
        text = data.decode("utf-8", "replace")
    else:
        text = str(data)
    text = text.replace("\x00", "")
    text = re.sub(
        r"(?m)^(\s*[A-Za-z_][A-Za-z0-9_]*\s*=\s*).*$",
        r"\1[redacted]",
        text,
    )
    text = re.sub(
        r"(?i)((?:password|passwd|secret|token)\s*[=:]\s*)\S+",
        r"\1[redacted]",
        text,
    )
    lines = [line.rstrip() for line in text.splitlines() if line.strip()]
    text = "\n".join(lines)
    if len(text) > 4000:
        text = text[:4000] + "\n[output truncated]"
    return text


def _openssl_env():
    env = os.environ.copy()
    env["LC_ALL"] = "C"
    env["LANG"] = "C"
    return env


def _openssl(args, data=None, timeout=OPENSSL_TIMEOUT_SECONDS, check=True):
    command = ["openssl"] + [str(arg) for arg in args]
    try:
        result = subprocess.run(
            command,
            input=data,
            stdin=subprocess.DEVNULL if data is None else None,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            timeout=timeout,
            env=_openssl_env(),
        )
    except FileNotFoundError:
        _error("openssl is required but was not found on PATH")
    except subprocess.TimeoutExpired:
        _error("openssl timed out")
    if check and result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "exit status %d" % result.returncode
        _error("openssl %s failed: %s" % (args[0], detail))
    return result


def _read_input_file(path, label):
    path = Path(path)
    if not path.is_absolute():
        _error("%s path must be absolute: %s" % (label, path))
    try:
        info = path.stat()
    except OSError as exc:
        _error("%s cannot be read: %s (%s)" % (label, path, exc.strerror or exc))
    if not stat.S_ISREG(info.st_mode):
        _error("%s is not a regular file: %s" % (label, path))
    if info.st_size > MAX_INPUT_BYTES:
        _error("%s is too large: %s" % (label, path))
    try:
        return path.read_bytes()
    except OSError as exc:
        _error("%s cannot be read: %s (%s)" % (label, path, exc.strerror or exc))


def _read_store_file(path, label):
    path = Path(path)
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0)
    try:
        fd = os.open(path, flags)
    except OSError as exc:
        _error("%s cannot be read: %s (%s)" % (label, path, exc.strerror or exc))
    try:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode):
            _error("%s is not a regular file: %s" % (label, path))
        if info.st_nlink != 1:
            _error("%s is hard-linked: %s" % (label, path))
        if info.st_size > MAX_INPUT_BYTES:
            _error("%s is too large: %s" % (label, path))
        chunks = []
        while True:
            chunk = os.read(fd, 65536)
            if not chunk:
                break
            chunks.append(chunk)
        return b"".join(chunks)
    except OSError as exc:
        _error("%s cannot be read: %s (%s)" % (label, path, exc.strerror or exc))
    finally:
        os.close(fd)


def _read_env_literal(directory):
    """Read only relevant .env values as literal text; never source the file."""
    path = Path(directory) / ".env"
    if not path.exists():
        return {}
    flags = os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0)
    try:
        fd = os.open(path, flags)
    except OSError as exc:
        _error("deployment .env cannot be read: %s (%s)" % (path, exc.strerror or exc))
    try:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode):
            _error("deployment .env is not a regular file: %s" % path)
        if info.st_size > MAX_ENV_BYTES:
            _error("deployment .env is too large: %s" % path)
        data = b""
        while True:
            chunk = os.read(fd, 65536)
            if not chunk:
                break
            data += chunk
    finally:
        os.close(fd)
    try:
        text = data.decode("utf-8")
    except UnicodeDecodeError:
        _error("deployment .env is not valid UTF-8: %s" % path)
    values = {}
    for raw in text.splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("export "):
            line = line[7:].lstrip()
        match = ENV_LINE_RE.match(line)
        if not match:
            continue
        key = match.group(1)
        if key not in RELEVANT_ENV_KEYS:
            continue
        value = match.group(2).strip()
        if len(value) >= 2 and value[0] == value[-1] and value[0] in ("'", '"'):
            value = value[1:-1]
        values[key] = value
    return values


def _validate_dns_name(host):
    if not host or len(host) > 253 or host.endswith("."):
        _error("public URL host is not a valid DNS name: %s" % host)
    labels = host.split(".")
    for label in labels:
        if not label or len(label) > 63 or not DNS_LABEL_RE.match(label):
            _error("public URL host is not a valid DNS name: %s" % host)
    return host


def _validate_host_literal(value):
    if not value:
        _error("empty host name")
    if any(ord(char) < 0x20 or ord(char) == 0x7f for char in value):
        _error("host name contains control characters")
    if value.startswith("["):
        if not value.endswith("]"):
            _error("IPv6 host must be bracketed: %s" % value)
        inner = value[1:-1]
        try:
            address = ipaddress.IPv6Address(inner)
        except ValueError:
            _error("invalid IPv6 host: %s" % value)
        if "%" in inner:
            _error("IPv6 zone identifiers are not supported: %s" % value)
        return address.compressed, True
    if ":" in value:
        _error("IPv6 hosts must be enclosed in brackets: %s" % value)
    try:
        address = ipaddress.IPv4Address(value)
        return str(address), True
    except ValueError:
        pass
    if not re.match(r"^[A-Za-z0-9.-]+$", value):
        _error("host name contains unsafe characters: %s" % value)
    return _validate_dns_name(value.lower()), False


def _parse_public_url(raw):
    if not isinstance(raw, str) or not raw:
        _error("public URL is empty")
    if raw != raw.strip():
        _error("public URL must not contain leading or trailing whitespace")
    if any(ord(char) < 0x20 or ord(char) == 0x7f for char in raw):
        _error("public URL contains control characters")
    if "\\" in raw or any(char.isspace() for char in raw):
        _error("public URL contains unsafe whitespace or backslash characters")
    try:
        parts = urlsplit(raw)
    except ValueError:
        _error("public URL cannot be parsed: %s" % raw)
    if parts.scheme.lower() != "https":
        _error("public URL must use https://")
    if parts.username is not None or parts.password is not None or "@" in parts.netloc:
        _error("public URL must not contain credentials")
    if parts.query or parts.fragment:
        _error("public URL must not contain a query or fragment")
    if parts.path not in ("", "/"):
        _error("public URL must be an origin with an optional trailing slash")
    if not parts.netloc:
        _error("public URL does not contain a host")
    if parts.netloc.endswith(":"):
        _error("public URL has an empty port")
    try:
        port = parts.port
    except ValueError:
        _error("public URL has an invalid port")
    if port is not None and (port < 1 or port > 65535):
        _error("public URL port must be between 1 and 65535")
    host = parts.hostname
    if not host:
        _error("public URL does not contain a host")
    host = host.lower()
    if "%" in host:
        _error("IPv6 zone identifiers are not supported")
    if ":" in host:
        if not parts.netloc.startswith("["):
            _error("IPv6 public URL hosts must be enclosed in brackets")
        try:
            address = ipaddress.IPv6Address(host)
        except ValueError:
            _error("public URL contains an invalid IPv6 address")
        host = address.compressed
        is_ip = True
        server_name = "[%s]" % host
    else:
        if parts.netloc.startswith("["):
            _error("brackets are only valid for IPv6 hosts")
        try:
            address = ipaddress.IPv4Address(host)
            host = str(address)
            is_ip = True
        except ValueError:
            host = _validate_dns_name(host)
            is_ip = False
        server_name = host
    if port is not None and port != 443:
        public_url = "https://%s:%d" % (server_name, port)
        host_header = "%s:%d" % (server_name, port)
    else:
        public_url = "https://%s" % server_name
        host_header = server_name
    return public_url, host, is_ip, server_name, host_header, port


def _validate_port(raw, label):
    text = str(raw).strip()
    if not re.match(r"^[0-9]{1,5}$", text):
        _error("%s must be a decimal port number" % label)
    value = int(text)
    if value < 1 or value > 65535:
        _error("%s must be between 1 and 65535" % label)
    return value


def _validate_upload_mib(raw):
    text = str(raw).strip()
    if not re.match(r"^[0-9]{1,4}$", text):
        _error("upload limit must be a bare integer from 1 to 4096 MiB")
    value = int(text)
    if value < 1 or value > 4096:
        _error("upload limit must be between 1 and 4096 MiB")
    return value


def _validate_project_name(raw):
    value = str(raw)
    if not PROJECT_RE.match(value):
        _error("project name must be lowercase letters, digits, underscore or hyphen")
    return value


def _paths_overlap(first, second):
    try:
        common = os.path.commonpath([str(first), str(second)])
    except ValueError:
        return False
    return common == str(first) or common == str(second)


def _load_settings(args, require_directory):
    raw_directory = getattr(args, "dir", None)
    if raw_directory is None:
        raw_directory = os.getcwd()
    if not os.path.isabs(raw_directory):
        _error("--dir must be an absolute path")
    directory = Path(os.path.realpath(raw_directory))
    if require_directory:
        if not directory.is_dir():
            _error("deployment directory does not exist: %s" % directory)
    env = _read_env_literal(directory) if directory.is_dir() else {}

    if getattr(args, "public_url", None) is not None:
        raw_public = args.public_url
    else:
        raw_public = env.get("SEALFORGE_PUBLIC_URL") or DEFAULT_PUBLIC_URL
    public_url, host, is_ip, server_name, host_header, url_port = _parse_public_url(raw_public)

    if getattr(args, "https_port", None) is not None:
        raw_port = args.https_port
    else:
        raw_port = env.get("SEALFORGE_HTTPS_PORT") or str(DEFAULT_HTTPS_PORT)
    https_port = _validate_port(raw_port, "HTTPS port")

    if getattr(args, "upload_mib", None) is not None:
        raw_upload = args.upload_mib
    else:
        raw_upload = env.get("SEALFORGE_MAX_UPLOAD_SIZE") or str(DEFAULT_UPLOAD_MIB)
    upload_mib = _validate_upload_mib(raw_upload)

    project = _validate_project_name(
        getattr(args, "project_name", None) or DEFAULT_PROJECT_NAME
    )
    source = getattr(args, "source", None) or "local"
    if source not in ("local", "hub"):
        _error("--source must be local or hub")
    usb = bool(getattr(args, "usb", False))

    settings = Settings(
        directory=directory,
        public_url=public_url,
        host=host,
        is_ip=is_ip,
        server_name=server_name,
        host_header=host_header,
        url_port=url_port,
        https_port=https_port,
        upload_mib=upload_mib,
        project=project,
        source=source,
        usb=usb,
    )

    tls_path = Path(os.path.abspath(str(settings.store_root)))
    if settings.store_root.exists():
        tls_path = Path(os.path.realpath(settings.store_root))
    for key, default in (("PKCS11_DIR", "./pkcs11"), ("TRUST_DIR", "./trust")):
        value = env.get(key) or default
        if any(ord(char) < 0x20 or ord(char) == 0x7f for char in value):
            _error("%s contains control characters" % key)
        other = Path(value)
        if not other.is_absolute():
            other = directory / other
        other = Path(os.path.abspath(str(other)))
        if other.exists():
            other = Path(os.path.realpath(other))
        if _paths_overlap(tls_path, other):
            _error(
                "the TLS store must not overlap %s (%s)" % (key, other)
            )
    return settings


def _assert_trusted_ancestors(directory):
    if os.geteuid() != 0:
        return
    current = Path(os.path.realpath(directory))
    while True:
        try:
            info = os.lstat(current)
        except OSError as exc:
            _error("cannot inspect deployment path %s: %s" % (current, exc.strerror or exc))
        if stat.S_ISLNK(info.st_mode):
            _error("deployment path contains a symbolic link: %s" % current)
        if not stat.S_ISDIR(info.st_mode):
            _error("deployment path is not a directory: %s" % current)
        if info.st_uid != 0:
            _error("deployment path is not owned by root: %s" % current)
        if info.st_mode & 0o022:
            _error("deployment path is writable by group or other: %s" % current)
        if current == Path("/"):
            break
        current = current.parent


def _secure_dir(path, create=False):
    path = Path(path)
    if not path.exists():
        if not create:
            _error("required TLS directory is missing: %s" % path)
        try:
            os.mkdir(path, 0o700)
        except OSError as exc:
            _error("cannot create TLS directory %s: %s" % (path, exc.strerror or exc))
    try:
        info = os.lstat(path)
    except OSError as exc:
        _error("cannot inspect TLS directory %s: %s" % (path, exc.strerror or exc))
    if stat.S_ISLNK(info.st_mode):
        _error("TLS store path must not be a symbolic link: %s" % path)
    if not stat.S_ISDIR(info.st_mode):
        _error("TLS store path is not a directory: %s" % path)
    if os.geteuid() == 0 and info.st_uid != 0:
        _error("TLS store path is not owned by root: %s" % path)
    try:
        os.chmod(path, 0o700)
    except OSError as exc:
        _error("cannot set permissions on %s: %s" % (path, exc.strerror or exc))
    return path


def _check_dir(path):
    path = Path(path)
    try:
        info = os.lstat(path)
    except OSError as exc:
        _error("required TLS directory is missing: %s (%s)" % (path, exc.strerror or exc))
    if stat.S_ISLNK(info.st_mode):
        _error("TLS store path must not be a symbolic link: %s" % path)
    if not stat.S_ISDIR(info.st_mode):
        _error("TLS store path is not a directory: %s" % path)
    return path


def _secure_file(path, mode, required=True):
    path = Path(path)
    try:
        info = os.lstat(path)
    except FileNotFoundError:
        if required:
            _error("required TLS file is missing: %s" % path)
        return False
    if stat.S_ISLNK(info.st_mode):
        _error("TLS store file must not be a symbolic link: %s" % path)
    if not stat.S_ISREG(info.st_mode):
        _error("TLS store entry is not a regular file: %s" % path)
    if info.st_nlink != 1:
        _error("TLS store file must not be hard-linked: %s" % path)
    if os.geteuid() == 0 and info.st_uid != 0:
        _error("TLS store file is not owned by root: %s" % path)
    try:
        os.chmod(path, mode)
    except OSError as exc:
        _error("cannot set permissions on %s: %s" % (path, exc.strerror or exc))
    return True


def _check_file(path, required=True):
    path = Path(path)
    try:
        info = os.lstat(path)
    except FileNotFoundError:
        if required:
            _error("required TLS file is missing: %s" % path)
        return False
    if stat.S_ISLNK(info.st_mode):
        _error("TLS store file must not be a symbolic link: %s" % path)
    if not stat.S_ISREG(info.st_mode):
        _error("TLS store entry is not a regular file: %s" % path)
    if info.st_nlink != 1:
        _error("TLS store file must not be hard-linked: %s" % path)
    return True


def _write_new_file(path, data, mode):
    path = Path(path)
    flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0)
    try:
        fd = os.open(path, flags, mode)
    except OSError as exc:
        _error("cannot create %s: %s" % (path, exc.strerror or exc))
    try:
        os.fchmod(fd, mode)
        offset = 0
        while offset < len(data):
            offset += os.write(fd, data[offset:])
        os.fsync(fd)
    except OSError as exc:
        _error("cannot write %s: %s" % (path, exc.strerror or exc))
    finally:
        os.close(fd)
    return path


def _atomic_write_file(path, data, mode):
    path = Path(path)
    parent = path.parent
    fd, temporary = tempfile.mkstemp(prefix=".%s.tmp." % path.name, dir=str(parent))
    temporary = Path(temporary)
    try:
        os.fchmod(fd, mode)
        offset = 0
        while offset < len(data):
            offset += os.write(fd, data[offset:])
        os.fsync(fd)
        os.close(fd)
        fd = -1
        os.replace(str(temporary), str(path))
        _fsync_dir(parent)
    finally:
        if fd >= 0:
            os.close(fd)
        if temporary.exists():
            temporary.unlink()
    return path


def _fsync_dir(path):
    flags = os.O_RDONLY | getattr(os, "O_DIRECTORY", 0)
    try:
        fd = os.open(path, flags)
    except OSError:
        return
    try:
        os.fsync(fd)
    except OSError:
        pass
    finally:
        os.close(fd)


def _unique_path(parent, prefix):
    path = Path(tempfile.mkdtemp(prefix=prefix, dir=str(parent)))
    path.rmdir()
    return path


def _remove_tree(path):
    path = Path(path)
    if not path.exists() and not path.is_symlink():
        return
    info = os.lstat(path)
    if stat.S_ISLNK(info.st_mode) or not stat.S_ISDIR(info.st_mode):
        _error("refusing to remove non-directory TLS store path: %s" % path)
    shutil.rmtree(path)


def _cert_der(pem):
    result = _openssl(["x509", "-outform", "DER"], data=pem)
    if not result.stdout:
        _error("certificate has no DER encoding")
    return result.stdout


def _certificate_pem_blocks(path, label, store=False):
    data = _read_store_file(path, label) if store else _read_input_file(path, label)
    if not data.strip():
        _error("%s is empty: %s" % (label, path))
    blocks = []
    position = 0
    for match in PEM_BLOCK_RE.finditer(data):
        if data[position:match.start()].strip():
            _error("%s contains non-certificate content: %s" % (label, path))
        block_type = match.group(1).decode("ascii", "replace")
        if block_type != "CERTIFICATE":
            _error(
                "%s must contain certificates only; found %s: %s"
                % (label, block_type, path)
            )
        body = re.sub(rb"\s+", b"", match.group(2))
        try:
            der = base64.b64decode(body, validate=True)
        except (ValueError, binascii.Error):
            _error("%s contains invalid base64 certificate data: %s" % (label, path))
        if not der:
            _error("%s contains an empty certificate: %s" % (label, path))
        try:
            blocks.append(ssl.DER_cert_to_PEM_cert(der).encode("ascii"))
        except (ValueError, ssl.SSLError):
            _error("%s contains invalid certificate DER: %s" % (label, path))
        position = match.end()
    if data[position:].strip():
        _error("%s contains trailing non-certificate content: %s" % (label, path))
    if not blocks:
        _error("%s does not contain a PEM certificate: %s" % (label, path))
    return blocks


def _parse_date_field(value, label):
    try:
        parsed = email.utils.parsedate_to_datetime(value)
    except (TypeError, ValueError):
        parsed = None
    if parsed is None:
        _error("%s has an unparsable date: %s" % (label, value))
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=datetime.timezone.utc)
    return parsed.astimezone(datetime.timezone.utc)


def _named_field(lines, prefix):
    for line in lines:
        if line.startswith(prefix):
            return line[len(prefix):].strip()
    return ""


def _cert_info(pem):
    named = _openssl(
        ["x509", "-noout", "-subject", "-issuer", "-nameopt", "RFC2253"], data=pem
    ).stdout.decode("utf-8", "replace").splitlines()
    dates = _openssl(
        ["x509", "-noout", "-startdate", "-enddate"], data=pem
    ).stdout.decode("utf-8", "replace").splitlines()
    text = _openssl(["x509", "-noout", "-text"], data=pem).stdout.decode(
        "utf-8", "replace"
    )
    subject = _named_field(named, "subject=")
    issuer = _named_field(named, "issuer=")
    not_before = _parse_date_field(
        _named_field(dates, "notBefore="), "certificate notBefore"
    )
    not_after = _parse_date_field(
        _named_field(dates, "notAfter="), "certificate notAfter"
    )
    san_match = SAN_LINE_RE.search(text)
    eku_match = EKU_LINE_RE.search(text)
    basic_match = BASIC_CONSTRAINTS_RE.search(text)
    usage_match = KEY_USAGE_RE.search(text)
    san_text = ""
    if san_match:
        san_text = " ".join(line.strip() for line in san_match.group(1).splitlines())
    return CertInfo(
        pem=pem,
        subject=subject,
        issuer=issuer,
        not_before=not_before,
        not_after=not_after,
        san_text=san_text,
        eku_text=eku_match.group(1).strip() if eku_match else "",
        basic_constraints_text=basic_match.group(1).strip() if basic_match else "",
        key_usage_text=usage_match.group(1).strip() if usage_match else "",
    )


def _parse_san_entries(text):
    if not text:
        return []
    entries = []
    for match in re.finditer(r"(?:^|,\s*)(DNS|IP Address):([^,]+)", text):
        kind = match.group(1)
        value = match.group(2).strip()
        if value:
            entries.append((kind, value))
    return entries


def _host_is_ip(host):
    try:
        ipaddress.ip_address(host)
        return True
    except ValueError:
        return False


def _san_entries_match(entries, host, is_ip):
    if is_ip:
        try:
            expected = ipaddress.ip_address(host)
        except ValueError:
            return False
        for kind, value in entries:
            if kind != "IP Address":
                continue
            if "%" in value:
                continue
            try:
                if ipaddress.ip_address(value) == expected:
                    return True
            except ValueError:
                continue
        return False
    expected = host.lower()
    for kind, value in entries:
        if kind != "DNS":
            continue
        name = value.strip().lower()
        if name == expected:
            return True
        if name.count("*") != 1 or not name.startswith("*."):
            continue
        suffix = name[2:]
        if suffix.count(".") < 1:
            continue
        if not expected.endswith("." + suffix):
            continue
        prefix = expected[: -(len(suffix) + 1)]
        if prefix and "." not in prefix:
            return True
    return False


def _validate_leaf(info, settings, label, expected_host=None):
    host = expected_host if expected_host is not None else settings.host
    is_ip = settings.is_ip if expected_host is None else _host_is_ip(host)
    now = datetime.datetime.now(datetime.timezone.utc)
    if info.not_before > now:
        _error("%s is not yet valid" % label)
    if info.not_after <= now:
        _error("%s has expired" % label)
    if info.eku_text:
        if (
            "TLS Web Server Authentication" not in info.eku_text
            and "serverAuth" not in info.eku_text
        ):
            _error("%s extendedKeyUsage does not allow TLS server authentication" % label)
    if not info.san_text:
        _error("%s has no subjectAltName extension" % label)
    entries = _parse_san_entries(info.san_text)
    if not entries:
        _error("%s has no DNS or IP subjectAltName entries" % label)
    if not _san_entries_match(entries, host, is_ip):
        _error("%s subjectAltName does not match the public host '%s'" % (label, host))


def _validate_ca_blocks(blocks, label):
    now = datetime.datetime.now(datetime.timezone.utc)
    for block in blocks:
        info = _cert_info(block)
        if "CA:TRUE" not in info.basic_constraints_text:
            _error("%s is not a CA certificate (basicConstraints CA:TRUE is required)" % label)
        if info.key_usage_text and "Certificate Sign" not in info.key_usage_text:
            _error("%s keyUsage does not allow certificate signing" % label)
        if info.not_after <= now:
            _error("%s has expired" % label)
    return b"".join(blocks)


def _temporary_cert_file(directory, name, pem):
    path = Path(directory) / name
    path.write_bytes(pem)
    os.chmod(path, 0o600)
    return path


def _verify_with_anchor(child_pem, anchor_pem, label):
    with tempfile.TemporaryDirectory(prefix="sealforge-tls-verify-") as temporary:
        child = _temporary_cert_file(temporary, "child.pem", child_pem)
        anchor = _temporary_cert_file(temporary, "anchor.pem", anchor_pem)
        result = _openssl(
            ["verify", "-partial_chain", "-CAfile", str(anchor), str(child)],
            check=False,
        )
        if result.returncode != 0:
            detail = _sanitize_output(result.stderr) or "signature verification failed"
            _error("%s is not correctly signed by its issuer: %s" % (label, detail))


def _verify_self(pem, label):
    _verify_with_anchor(pem, pem, label)


def _verify_system(leaf_pem, intermediates, label):
    with tempfile.TemporaryDirectory(prefix="sealforge-tls-verify-") as temporary:
        leaf = _temporary_cert_file(temporary, "leaf.pem", leaf_pem)
        command = ["verify"]
        if intermediates:
            chain = _temporary_cert_file(
                temporary, "intermediates.pem", b"".join(intermediates)
            )
            command.extend(["-untrusted", str(chain)])
        command.append(str(leaf))
        result = _openssl(command, check=False)
        if result.returncode != 0:
            detail = _sanitize_output(result.stderr) or "chain verification failed"
            _error(
                "%s is not trusted by the system CA anchors; supply --ca for a "
                "private root (%s)" % (label, detail)
            )


def _verify_explicit(leaf_pem, intermediates, ca_pem, label):
    with tempfile.TemporaryDirectory(prefix="sealforge-tls-verify-") as temporary:
        leaf = _temporary_cert_file(temporary, "leaf.pem", leaf_pem)
        anchor = _temporary_cert_file(temporary, "ca.pem", ca_pem)
        command = ["verify", "-partial_chain", "-CAfile", str(anchor)]
        if intermediates:
            chain = _temporary_cert_file(
                temporary, "intermediates.pem", b"".join(intermediates)
            )
            command.extend(["-untrusted", str(chain)])
        command.append(str(leaf))
        result = _openssl(command, check=False)
        if result.returncode != 0:
            detail = _sanitize_output(result.stderr) or "chain verification failed"
            _error("%s does not verify against the supplied CA: %s" % (label, detail))


def _validate_chain(blocks, info, ca_pem, label):
    fingerprints = set()
    for block in blocks:
        digest = hashlib.sha256(_cert_der(block)).hexdigest()
        if digest in fingerprints:
            _error("%s contains a duplicate certificate" % label)
        fingerprints.add(digest)
    for index in range(len(blocks) - 1):
        _verify_with_anchor(blocks[index], blocks[index + 1], label)
    last = _cert_info(blocks[-1])
    leaf_self_signed = False
    if last.subject == last.issuer:
        _verify_self(blocks[-1], label)
    if info.subject == info.issuer:
        _verify_self(info.pem, label)
        leaf_self_signed = True
    if ca_pem is not None:
        _verify_explicit(info.pem, blocks[1:], ca_pem, label)
        return "private CA"
    if leaf_self_signed:
        return "self-signed"
    _verify_system(info.pem, blocks[1:], label)
    return "system CA"


def _validate_key_pem(data, label):
    stripped = data.strip()
    match = re.match(
        rb"^-----BEGIN ([A-Z0-9 ]*PRIVATE KEY)-----\s*(.*?)\s*"
        rb"-----END \1-----\s*$",
        stripped,
        re.DOTALL,
    )
    if not match:
        _error("%s is not a single PEM private key" % label)
    key_type = match.group(1).decode("ascii", "replace")
    if "ENCRYPTED" in key_type:
        _error(
            "%s is encrypted; decrypt it first (no interactive passphrase "
            "prompt is available)" % label
        )
    if not match.group(2).strip():
        _error("%s is an empty PEM private key" % label)
    return key_type


def _validate_key_file(path, label, store=False):
    data = _read_store_file(path, label) if store else _read_input_file(path, label)
    _validate_key_pem(data, label)
    result = _openssl(
        ["pkey", "-in", str(path), "-noout", "-check", "-passin", "pass:"],
        check=False,
    )
    if result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "unsupported private key"
        _error(
            "%s cannot be read noninteractively (encrypted or unsupported keys "
            "are rejected): %s" % (label, detail)
        )


def _cert_public_der(pem, label):
    public_pem = _openssl(["x509", "-noout", "-pubkey"], data=pem).stdout
    result = _openssl(["pkey", "-pubin", "-outform", "DER"], data=public_pem)
    if not result.stdout:
        _error("%s has no public key" % label)
    return result.stdout


def _key_public_der(path, label):
    result = _openssl(
        ["pkey", "-in", str(path), "-pubout", "-outform", "DER", "-passin", "pass:"]
    )
    if not result.stdout:
        _error("%s has no public key" % label)
    return result.stdout


def _key_matches(cert_pem, key_path, label, store=False):
    cert_public = _cert_public_der(cert_pem, label)
    key_public = _key_public_der(key_path, label)
    if hashlib.sha256(cert_public).digest() != hashlib.sha256(key_public).digest():
        _error("%s and private key do not match" % label)


def _validate_pair(
    cert_path,
    key_path,
    settings,
    ca_path=None,
    label="TLS certificate",
    store=False,
    expected_host=None,
):
    blocks = _certificate_pem_blocks(cert_path, label, store=store)
    leaf = blocks[0]
    info = _cert_info(leaf)
    _validate_leaf(info, settings, label, expected_host=expected_host)
    _validate_key_file(key_path, label, store=store)
    _key_matches(leaf, key_path, label, store=store)
    ca_pem = None
    if ca_path is not None:
        ca_blocks = _certificate_pem_blocks(ca_path, label + " CA", store=store)
        ca_pem = _validate_ca_blocks(ca_blocks, label + " CA")
    trust = _validate_chain(blocks, info, ca_pem, label)
    return PairValidation(leaf, b"".join(blocks), info.der, info, trust, ca_pem)


def _read_csr(path, label, store=False):
    data = _read_store_file(path, label) if store else _read_input_file(path, label)
    match = re.match(
        rb"^-----BEGIN (?:NEW )?CERTIFICATE REQUEST-----\s*(.*?)\s*"
        rb"-----END (?:NEW )?CERTIFICATE REQUEST-----\s*$",
        data.strip(),
        re.DOTALL,
    )
    if not match:
        _error("%s is not a single PEM certificate request" % label)
    if not match.group(1).strip():
        _error("%s is empty" % label)
    return data


def _csr_public_der(path, label):
    public_pem = _openssl(["req", "-in", str(path), "-noout", "-pubkey"]).stdout
    result = _openssl(["pkey", "-pubin", "-outform", "DER"], data=public_pem)
    if not result.stdout:
        _error("%s has no public key" % label)
    return result.stdout


def _validate_csr(csr_path, key_path, label, store=False, expected_host=None,
                  expected_is_ip=None):
    _read_csr(csr_path, label, store=store)
    result = _openssl(
        ["req", "-in", str(csr_path), "-noout", "-verify"], check=False
    )
    if result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "request signature is invalid"
        _error("%s is not a valid certificate request: %s" % (label, detail))
    csr_public = _csr_public_der(csr_path, label)
    key_public = _key_public_der(key_path, label)
    if hashlib.sha256(csr_public).digest() != hashlib.sha256(key_public).digest():
        _error("%s does not match the pending private key" % label)
    if expected_host is not None:
        text = _openssl(["req", "-in", str(csr_path), "-noout", "-text"]).stdout.decode(
            "utf-8", "replace"
        )
        match = SAN_LINE_RE.search(text)
        san_text = ""
        if match:
            san_text = " ".join(line.strip() for line in match.group(1).splitlines())
        entries = _parse_san_entries(san_text)
        if not entries or not _san_entries_match(
            entries, expected_host, bool(expected_is_ip)
        ):
            _error("%s subjectAltName does not match the public host" % label)


def _render_instance_conf(settings):
    host, _ = _validate_host_literal(settings.server_name)
    if host != settings.host and settings.server_name != "[%s]" % settings.host:
        _error("internal error: unsafe server_name")
    return (
        "server_name %s;\nclient_max_body_size %dm;\n"
        % (settings.server_name, settings.nginx_upload_mib)
    ).encode("ascii")


def _validate_instance_conf_bytes(data):
    if len(data) > MAX_CONF_BYTES:
        _error("generated nginx instance.conf is too large")
    try:
        text = data.decode("ascii")
    except UnicodeDecodeError:
        _error("generated nginx instance.conf is not ASCII")
    for char in text:
        if ord(char) < 0x20 and char not in "\n\r\t":
            _error("generated nginx instance.conf contains control characters")
    lines = [line.strip() for line in text.splitlines() if line.strip()]
    if len(lines) != 2:
        _error("instance.conf must contain exactly server_name and client_max_body_size")
    server_match = re.match(r"^server_name ([^;\s]+);$", lines[0])
    body_match = re.match(r"^client_max_body_size ([0-9]+)m;$", lines[1])
    if not server_match or not body_match:
        _error("instance.conf contains an unsupported directive")
    host, is_ip = _validate_host_literal(server_match.group(1))
    nginx_mib = int(body_match.group(1))
    if nginx_mib < 1 + NGINX_UPLOAD_EXTRA_MIB or nginx_mib > 4096 + NGINX_UPLOAD_EXTRA_MIB:
        _error("instance.conf client_max_body_size is out of range")
    return SavedConfig(host, is_ip, server_match.group(1), nginx_mib)


def _parse_instance_conf(path, store=True):
    data = _read_store_file(path, "nginx instance.conf") if store else _read_input_file(
        path, "nginx instance.conf"
    )
    return _validate_instance_conf_bytes(data)


def _store_entries(root):
    entries = []
    with os.scandir(str(root)) as iterator:
        for entry in iterator:
            entries.append(entry)
    entries.sort(key=lambda item: item.name)
    return entries


def _check_store_layout(settings, allow_recovery=False):
    _check_dir(settings.store_root)
    for entry in _store_entries(settings.store_root):
        name = entry.name
        if name == ".lock":
            _check_file(Path(entry.path), required=True)
            continue
        if name in ("active", "pending", "previous"):
            _check_dir(Path(entry.path))
            continue
        if allow_recovery and name.startswith(RECOVERY_PREFIXES):
            _check_dir(Path(entry.path))
            continue
        _error("unexpected entry in TLS store: %s" % Path(entry.path))


def _secure_store_layout(settings, allow_recovery=False):
    _secure_dir(settings.store_root)
    for entry in _store_entries(settings.store_root):
        name = entry.name
        if name == ".lock":
            _secure_file(Path(entry.path), 0o600, required=True)
            continue
        if name in ("active", "pending", "previous"):
            _secure_dir(Path(entry.path))
            continue
        if allow_recovery and name.startswith(RECOVERY_PREFIXES):
            _secure_dir(Path(entry.path))
            continue
        _error("unexpected entry in TLS store: %s" % Path(entry.path))


def _check_active_layout(settings, require_config=True):
    _check_dir(settings.active)
    names = set()
    for entry in _store_entries(settings.active):
        if entry.name not in ACTIVE_ENTRIES:
            _error("unexpected entry in tls/active: %s" % Path(entry.path))
        _check_file(Path(entry.path), required=True)
        names.add(entry.name)
    for required in ("fullchain.pem", "key.pem"):
        if required not in names:
            _error("tls/active is missing %s" % required)
    if require_config and "instance.conf" not in names:
        _error("tls/active is missing instance.conf")


def _secure_active_layout(settings, require_config=True):
    _secure_dir(settings.active)
    names = set()
    for entry in _store_entries(settings.active):
        if entry.name not in ACTIVE_ENTRIES:
            _error("unexpected entry in tls/active: %s" % Path(entry.path))
        mode = 0o600 if entry.name == "key.pem" else 0o644
        _secure_file(Path(entry.path), mode, required=True)
        names.add(entry.name)
    for required in ("fullchain.pem", "key.pem"):
        if required not in names:
            _error("tls/active is missing %s" % required)
    if require_config and "instance.conf" not in names:
        _error("tls/active is missing instance.conf")


def _check_pending_layout(settings, required=True):
    if not settings.pending.exists():
        if required:
            _error("no pending CSR exists; run the csr command first")
        return False
    _check_dir(settings.pending)
    names = set()
    for entry in _store_entries(settings.pending):
        if entry.name not in PENDING_ENTRIES:
            _error("unexpected entry in tls/pending: %s" % Path(entry.path))
        _check_file(Path(entry.path), required=True)
        names.add(entry.name)
    for name in PENDING_ENTRIES:
        if name not in names:
            _error("tls/pending is missing %s" % name)
    return True


def _secure_pending_layout(settings):
    _secure_dir(settings.pending)
    names = set()
    for entry in _store_entries(settings.pending):
        if entry.name not in PENDING_ENTRIES:
            _error("unexpected entry in tls/pending: %s" % Path(entry.path))
        mode = 0o600 if entry.name == "key.pem" else 0o644
        _secure_file(Path(entry.path), mode, required=True)
        names.add(entry.name)
    for name in PENDING_ENTRIES:
        if name not in names:
            _error("tls/pending is missing %s" % name)


def _check_previous_layout(settings):
    _check_dir(settings.previous)
    names = set()
    for entry in _store_entries(settings.previous):
        if entry.name not in ACTIVE_ENTRIES:
            _error("unexpected entry in tls/previous: %s" % Path(entry.path))
        _check_file(Path(entry.path), required=True)
        names.add(entry.name)
    for name in ("fullchain.pem", "key.pem"):
        if name not in names:
            _error("tls/previous is missing %s" % name)


def _assert_fresh_store(settings):
    if not settings.store_root.exists():
        return
    _check_dir(settings.store_root)
    for entry in _store_entries(settings.store_root):
        if entry.name == ".lock":
            _check_file(Path(entry.path), required=True)
            continue
        _error(
            "TLS store is already initialized or damaged (%s); refusing to "
            "replace it" % Path(entry.path)
        )


@contextlib.contextmanager
def _exclusive_lock(settings, create):
    _assert_trusted_ancestors(settings.directory)
    _secure_dir(settings.store_root, create=create)
    lock_path = settings.lock
    flags = os.O_RDWR | os.O_CREAT | getattr(os, "O_NOFOLLOW", 0)
    try:
        fd = os.open(lock_path, flags, 0o600)
    except OSError as exc:
        _error("cannot open TLS store lock %s: %s" % (lock_path, exc.strerror or exc))
    try:
        info = os.fstat(fd)
        if not stat.S_ISREG(info.st_mode):
            _error("TLS store lock is not a regular file: %s" % lock_path)
        if info.st_nlink != 1:
            _error("TLS store lock is hard-linked: %s" % lock_path)
        if os.geteuid() == 0 and info.st_uid != 0:
            _error("TLS store lock is not owned by root: %s" % lock_path)
        os.fchmod(fd, 0o600)
        fcntl.flock(fd, fcntl.LOCK_EX)
        yield
    finally:
        try:
            fcntl.flock(fd, fcntl.LOCK_UN)
        finally:
            os.close(fd)


def _compose_env():
    env = os.environ.copy()
    for key in COMPOSE_SCRUB_KEYS:
        env.pop(key, None)
    return env


def _compose_command(settings, args):
    for compose_file in settings.compose_files:
        if not compose_file.is_file():
            _error("required Compose file is missing: %s" % compose_file)
    command = [
        "docker",
        "compose",
        "--project-directory",
        str(settings.directory),
        "-p",
        settings.project,
    ]
    env_file = settings.directory / ".env"
    if env_file.is_file():
        command.extend(["--env-file", str(env_file)])
    for compose_file in settings.compose_files:
        command.extend(["-f", str(compose_file)])
    command.extend(args)
    return command, _compose_env()


def _run_process(command, settings, env, timeout, label):
    try:
        return subprocess.run(
            command,
            cwd=str(settings.directory),
            env=env,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            timeout=timeout,
        )
    except FileNotFoundError:
        _error("docker is required but was not found on PATH")
    except subprocess.TimeoutExpired:
        _error("%s timed out" % label)
    except OSError as exc:
        _error("%s failed to start: %s" % (label, exc.strerror or exc))


def _run_docker(settings, args, timeout=DOCKER_TIMEOUT_SECONDS):
    result = _run_process(
        ["docker"] + list(args), settings, _compose_env(), timeout, "docker command"
    )
    if result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "exit status %d" % result.returncode
        _error("docker command failed: %s" % detail)
    return result


def _run_compose(settings, args, timeout=COMPOSE_TIMEOUT_SECONDS):
    command, env = _compose_command(settings, args)
    result = _run_process(command, settings, env, timeout, "docker compose command")
    if result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "exit status %d" % result.returncode
        _error("docker compose %s failed: %s" % (args[0], detail))
    return result


def _assert_project_recipe(settings):
    result = _run_docker(
        settings,
        [
            "ps",
            "--filter",
            "label=com.docker.compose.project=%s" % settings.project,
            "--format",
            "{{.ID}}",
        ],
    )
    identifiers = result.stdout.decode("utf-8", "replace").split()
    if not identifiers:
        return
    inspected = _run_docker(
        settings,
        ["inspect", "--format", "{{json .Config.Labels}}"] + identifiers,
    )
    expected_files = [os.path.realpath(str(path)) for path in settings.compose_files]
    expected_directory = os.path.realpath(str(settings.directory))
    for line in inspected.stdout.decode("utf-8", "replace").splitlines():
        if not line.strip():
            continue
        try:
            labels = json.loads(line)
        except ValueError:
            _error("cannot read the existing Compose project labels")
        if not isinstance(labels, dict):
            _error("cannot read the existing Compose project labels")
        if labels.get("com.docker.compose.project") != settings.project:
            _error("existing Docker containers do not belong to project %s" % settings.project)
        working_directory = labels.get("com.docker.compose.project.working_dir")
        config_files = labels.get("com.docker.compose.project.config_files")
        if not working_directory or not config_files:
            _error(
                "Compose project %s is running without recipe labels; stop it "
                "explicitly before rotating TLS" % settings.project
            )
        if os.path.realpath(working_directory) != expected_directory:
            _error(
                "Compose project %s is running from a different deployment "
                "directory (%s)" % (settings.project, working_directory)
            )
        actual_files = [
            os.path.realpath(item.strip())
            for item in config_files.split(",")
            if item.strip()
        ]
        if actual_files != expected_files:
            _error(
                "Compose project %s is running from a different deployment "
                "recipe; stop it explicitly before rotating TLS"
                % settings.project
            )


def _compose_stop_nginx(settings):
    _run_compose(settings, ["stop", "nginx"])


def _compose_recreate_nginx(settings):
    _run_compose(
        settings,
        [
            "up",
            "-d",
            "--no-deps",
            "--force-recreate",
            "--no-build",
            "--pull",
            "never",
            "nginx",
        ],
    )


def _first_cert_der(path, label, store=True):
    blocks = _certificate_pem_blocks(path, label, store=store)
    return _cert_der(blocks[0])


def _active_leaf_der(settings):
    return _first_cert_der(settings.active / "fullchain.pem", "active TLS certificate")


def _validate_active(settings):
    ca_path = settings.active / "ca.pem"
    return _validate_pair(
        settings.active / "fullchain.pem",
        settings.active / "key.pem",
        settings,
        ca_path=ca_path if ca_path.exists() else None,
        label="active TLS certificate",
        store=True,
    )


def _validate_previous(settings):
    _check_previous_layout(settings)
    config_path = settings.previous / "instance.conf"
    if config_path.exists():
        config = _parse_instance_conf(config_path)
        expected_host = config.host
    else:
        config = SavedConfig(
            settings.host,
            settings.is_ip,
            settings.server_name,
            settings.nginx_upload_mib,
        )
        expected_host = settings.host
    ca_path = settings.previous / "ca.pem"
    validation = _validate_pair(
        settings.previous / "fullchain.pem",
        settings.previous / "key.pem",
        settings,
        ca_path=ca_path if ca_path.exists() else None,
        label="previous TLS certificate",
        store=True,
        expected_host=expected_host,
    )
    return validation, config


def _trust_file(settings):
    ca_path = settings.active / "ca.pem"
    if ca_path.exists():
        return ca_path
    try:
        blocks = _certificate_pem_blocks(
            settings.active / "fullchain.pem", "active TLS certificate", store=True
        )
        info = _cert_info(blocks[0])
        if info.subject == info.issuer:
            return settings.active / "fullchain.pem"
    except TlsError:
        return None
    return None


def _ssl_context(settings):
    context = ssl.create_default_context()
    trust_file = _trust_file(settings)
    if trust_file is not None:
        try:
            context.load_verify_locations(cafile=str(trust_file))
        except (OSError, ssl.SSLError) as exc:
            _error("cannot load the TLS trust file %s: %s" % (trust_file, exc))
    context.check_hostname = True
    context.verify_mode = ssl.CERT_REQUIRED
    if hasattr(ssl, "TLSVersion"):
        context.minimum_version = ssl.TLSVersion.TLSv1_2
    return context


def _read_http_response(tls_socket):
    try:
        response = http.client.HTTPResponse(tls_socket, method="GET")
        response.begin()
        if response.status != 200:
            _error("health endpoint returned HTTP %d" % response.status)
        body = response.read(65537)
    except (http.client.HTTPException, OSError, ssl.SSLError) as exc:
        _error("health response is invalid: %s" % exc)
    if len(body) > 65536:
        _error("health response is too large")
    return body


def _request_health(tls_socket, settings):
    request = (
        "GET /health HTTP/1.1\r\n"
        "Host: %s\r\n"
        "Connection: close\r\n"
        "User-Agent: sealforge-tls/1\r\n"
        "\r\n" % settings.host_header
    ).encode("ascii")
    try:
        tls_socket.sendall(request)
    except OSError as exc:
        _error("health request failed: %s" % (exc.strerror or exc))
    body = _read_http_response(tls_socket)
    try:
        payload = json.loads(body.decode("utf-8"))
    except (UnicodeDecodeError, ValueError):
        _error("health endpoint did not return JSON")
    status = payload.get("status") if isinstance(payload, dict) else None
    if status not in ("Healthy", "Degraded"):
        _error("health endpoint reported an unacceptable status: %r" % status)
    return status


def _probe_once(settings, host, expected_leaf_der, health):
    context = _ssl_context(settings)
    try:
        raw_socket = socket.create_connection(
            ("127.0.0.1", settings.https_port), timeout=5
        )
    except OSError as exc:
        _error("cannot connect to 127.0.0.1:%d (%s)" % (settings.https_port, exc.strerror or exc))
    try:
        tls_socket = context.wrap_socket(raw_socket, server_hostname=host)
    except (ssl.SSLError, OSError) as exc:
        raw_socket.close()
        _error("TLS verification failed: %s" % exc)
    try:
        peer = tls_socket.getpeercert(binary_form=True)
        if not peer:
            _error("the proxy did not present a certificate")
        if hashlib.sha256(peer).digest() != hashlib.sha256(expected_leaf_der).digest():
            _error("the proxy presented a certificate that does not match the active leaf")
        if health:
            try:
                status = _request_health(tls_socket, settings)
            except TlsError as exc:
                _error("TLS was verified, but application health failed: %s" % exc)
            return status
        return None
    finally:
        try:
            tls_socket.close()
        except OSError:
            pass


def _probe_endpoint(settings, host, expected_leaf_der, health=False, quiet=False):
    last_error = None
    for attempt in range(PROBE_ATTEMPTS):
        try:
            health_status = _probe_once(settings, host, expected_leaf_der, health)
            fingerprint = hashlib.sha256(expected_leaf_der).hexdigest().upper()
            message = "TLS verified for %s on 127.0.0.1:%d (leaf SHA-256 %s)" % (
                host,
                settings.https_port,
                fingerprint,
            )
            if health:
                message += "; application health: %s" % health_status
            if not quiet:
                print(message)
            return health_status
        except (TlsError, ssl.SSLError, OSError, ValueError) as exc:
            last_error = exc
            if attempt + 1 < PROBE_ATTEMPTS:
                time.sleep(PROBE_DELAY_SECONDS)
    _error(
        "TLS endpoint verification failed after %d attempts: %s"
        % (PROBE_ATTEMPTS, last_error)
    )


def _remove_pending_files(settings):
    if not settings.pending.exists():
        return
    for name in ("key.pem", "request.csr"):
        path = settings.pending / name
        if path.exists() or path.is_symlink():
            if path.is_symlink() or not path.is_file():
                _error("refusing to remove an unsafe pending entry: %s" % path)
            path.unlink()
    try:
        settings.pending.rmdir()
    except OSError:
        pass


def _recover_current(settings, host, leaf_der):
    try:
        _compose_recreate_nginx(settings)
        _probe_endpoint(settings, host, leaf_der, quiet=True)
        return True
    except TlsError:
        return False


def _rollback_after_failure(settings, candidate_error):
    if not settings.previous.exists():
        _error(
            "new TLS certificate failed verification (%s); no previous pair is "
            "available; recoverable files remain in %s"
            % (candidate_error, settings.active)
        )
    try:
        previous_validation, previous_config = _validate_previous(settings)
    except TlsError as exc:
        _error(
            "new TLS certificate failed verification (%s); the previous pair "
            "is not valid (%s); recoverable files remain in %s and %s"
            % (candidate_error, exc, settings.active, settings.previous)
        )
    failed_path = _unique_path(settings.store_root, ".failed-")
    try:
        os.rename(settings.active, failed_path)
    except OSError as exc:
        _error(
            "new TLS certificate failed verification (%s); the failed active "
            "pair could not be preserved (%s)"
            % (candidate_error, exc.strerror or exc)
        )
    try:
        os.rename(settings.previous, settings.active)
    except OSError as exc:
        try:
            os.rename(failed_path, settings.active)
        except OSError:
            pass
        _error(
            "new TLS certificate failed verification (%s); the previous pair "
            "could not be restored (%s); recoverable files remain in %s and %s"
            % (candidate_error, exc.strerror or exc, settings.active, failed_path)
        )
    try:
        _compose_recreate_nginx(settings)
        _probe_endpoint(settings, previous_config.host, previous_validation.leaf_der, quiet=True)
    except TlsError as exc:
        _error(
            "new TLS certificate failed verification (%s); the previous pair "
            "was restored but its endpoint could not be verified (%s); "
            "recoverable files remain in %s and %s"
            % (candidate_error, exc, settings.active, failed_path)
        )
    _remove_tree(failed_path)
    _error(
        "new TLS certificate failed verification (%s); the previous "
        "certificate was restored and verified" % candidate_error
    )


def _activate_candidate(settings, candidate, pending_cleanup=False):
    validation = candidate.validation
    _assert_project_recipe(settings)
    _check_active_layout(settings)
    old_config = _parse_instance_conf(settings.active / "instance.conf")
    old_leaf = _active_leaf_der(settings)
    if settings.previous.exists():
        _validate_previous(settings)
        _remove_tree(settings.previous)
    _compose_stop_nginx(settings)
    try:
        os.rename(settings.active, settings.previous)
    except OSError as exc:
        if _recover_current(settings, old_config.host, old_leaf):
            _error(
                "could not preserve the current TLS pair (%s); the current "
                "certificate remains active and verified" % (exc.strerror or exc)
            )
        _error(
            "could not preserve the current TLS pair (%s); nginx may be "
            "stopped and the current files remain in %s"
            % (exc.strerror or exc, settings.active)
        )
    try:
        candidate.preserve()
        os.rename(candidate.stage, settings.active)
    except OSError as exc:
        try:
            os.rename(settings.previous, settings.active)
        except OSError:
            _error(
                "could not switch to the new TLS pair (%s); recoverable files "
                "remain in %s and %s"
                % (exc.strerror or exc, settings.previous, candidate.stage)
            )
        if _recover_current(settings, old_config.host, old_leaf):
            _error(
                "could not switch to the new TLS pair (%s); the current "
                "certificate remains active and verified" % (exc.strerror or exc)
            )
        _error(
            "could not switch to the new TLS pair (%s); nginx may be stopped "
            "and the current files remain in %s" % (exc.strerror or exc, settings.active)
        )
    _fsync_dir(settings.store_root)
    try:
        _compose_recreate_nginx(settings)
        _probe_endpoint(settings, settings.host, validation.leaf_der, quiet=True)
    except TlsError as exc:
        _rollback_after_failure(settings, exc)
    if pending_cleanup:
        _remove_pending_files(settings)
    return validation.info.fingerprint


def _activate_previous(settings):
    _assert_project_recipe(settings)
    validation, config = _validate_previous(settings)
    config_path = settings.previous / "instance.conf"
    if not config_path.exists():
        _atomic_write_file(
            config_path,
            _render_instance_conf(settings),
            0o644,
        )
    saved_active = None
    _compose_stop_nginx(settings)
    if settings.active.exists() or settings.active.is_symlink():
        try:
            _secure_dir(settings.active)
        except TlsError as exc:
            _error("cannot preserve the current active pair: %s" % exc)
        saved_active = _unique_path(settings.store_root, ".rollback-current-")
        try:
            os.rename(settings.active, saved_active)
        except OSError as exc:
            _error(
                "could not preserve the current active pair (%s); no TLS files "
                "were replaced" % (exc.strerror or exc)
            )
    try:
        os.rename(settings.previous, settings.active)
    except OSError as exc:
        if saved_active is not None:
            try:
                os.rename(saved_active, settings.active)
            except OSError:
                pass
        _error(
            "could not restore the previous TLS pair (%s); recoverable files "
            "remain in %s" % (exc.strerror or exc, settings.store_root)
        )
    _fsync_dir(settings.store_root)
    try:
        _compose_recreate_nginx(settings)
        _probe_endpoint(settings, config.host, validation.leaf_der, quiet=True)
    except TlsError as exc:
        _error(
            "the previous TLS pair was restored but its endpoint could not be "
            "verified (%s); recoverable files remain in %s%s"
            % (
                exc,
                settings.active,
                " and %s" % saved_active if saved_active is not None else "",
            )
        )
    if saved_active is not None:
        _remove_tree(saved_active)
    return validation.info.fingerprint


def require_root():
    if os.geteuid() != 0:
        _error("this command changes the TLS store and must run as root")


def _cert_bytes_from_input(path, label):
    blocks = _certificate_pem_blocks(path, label, store=False)
    return b"".join(blocks)


def _key_bytes_from_input(path, label):
    data = _read_input_file(path, label)
    _validate_key_pem(data, label)
    return data


def _ca_bytes_from_input(path, label):
    blocks = _certificate_pem_blocks(path, label, store=False)
    return _validate_ca_blocks(blocks, label)


class Candidate:
    def __init__(self, stage, validation):
        self.stage = stage
        self.validation = validation
        self.keep = False

    def preserve(self):
        self.keep = True


@contextlib.contextmanager
def _candidate_stage(settings, cert_bytes, key_bytes, ca_bytes, config_bytes, label):
    stage = Path(tempfile.mkdtemp(prefix=".stage-", dir=str(settings.store_root)))
    os.chmod(stage, 0o700)
    candidate = Candidate(stage, None)
    try:
        _write_new_file(stage / "fullchain.pem", cert_bytes, 0o644)
        _write_new_file(stage / "key.pem", key_bytes, 0o600)
        _write_new_file(stage / "instance.conf", config_bytes, 0o644)
        if ca_bytes is not None:
            _write_new_file(stage / "ca.pem", ca_bytes, 0o644)
        parsed = _validate_instance_conf_bytes(config_bytes)
        if parsed.host != settings.host or parsed.nginx_upload_mib != settings.nginx_upload_mib:
            _error("generated instance.conf does not match the requested settings")
        ca_path = stage / "ca.pem" if ca_bytes is not None else None
        candidate.validation = _validate_pair(
            stage / "fullchain.pem",
            stage / "key.pem",
            settings,
            ca_path=ca_path,
            label=label,
            store=True,
        )
        yield candidate
    finally:
        if not candidate.keep and (stage.exists() or stage.is_symlink()):
            _remove_tree(stage)


def _generate_self_signed(stage, settings):
    key_path = stage / "key.pem"
    cert_path = stage / "fullchain.pem"
    san = ("IP:%s" if settings.is_ip else "DNS:%s") % settings.host
    result = _openssl(
        [
            "req",
            "-x509",
            "-newkey",
            "rsa:3072",
            "-sha256",
            "-nodes",
            "-days",
            "365",
            "-keyout",
            str(key_path),
            "-out",
            str(cert_path),
            "-subj",
            "/CN=%s" % settings.host,
            "-addext",
            "subjectAltName=%s" % san,
            "-addext",
            "basicConstraints=critical,CA:FALSE",
            "-addext",
            "keyUsage=critical,digitalSignature,keyEncipherment",
            "-addext",
            "extendedKeyUsage=serverAuth",
        ],
        check=False,
    )
    if result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "generation failed"
        _error("self-signed certificate generation failed: %s" % detail)
    os.chmod(key_path, 0o600)
    os.chmod(cert_path, 0o644)
    key_bytes = _read_store_file(key_path, "generated private key")
    _validate_key_pem(key_bytes, "generated private key")
    cert_bytes = b"".join(
        _certificate_pem_blocks(cert_path, "generated certificate", store=True)
    )
    return cert_bytes, key_bytes


def _print_cert_summary(info, trust):
    print("Subject:     %s" % info.subject)
    print("Issuer:      %s" % info.issuer)
    print("Not before:  %s" % info.not_before.isoformat())
    print("Not after:   %s" % info.not_after.isoformat())
    print("SAN:         %s" % (info.san_text or "(none)"))
    print("SHA-256:     %s" % info.fingerprint)
    print("Trust:       %s" % trust)


def _print_settings(settings):
    print("Deployment:  %s" % settings.directory)
    print("Public URL:  %s" % settings.public_url)
    print("Public host: %s" % settings.host)
    print("Public port: %s" % (settings.url_port if settings.url_port else 443))
    print("HTTPS port:  %d (host port mapped to container 443)" % settings.https_port)
    print("Upload:      %d MiB (nginx body limit %dm)" % (settings.upload_mib, settings.nginx_upload_mib))
    print("Project:     %s" % settings.project)
    print("Source:      %s" % settings.source)
    print("USB:         %s" % ("true" if settings.usb else "false"))
    print("TLS store:   %s" % settings.store_root)


def cmd_validate(settings, args):
    _print_settings(settings)
    has_cert = bool(getattr(args, "cert", None))
    has_key = bool(getattr(args, "key", None))
    has_ca = bool(getattr(args, "ca", None))
    if not has_cert and not has_key:
        if has_ca:
            _error("--ca requires --cert and --key")
        print("TLS settings valid.")
        return 0
    if not has_cert or not has_key:
        _error("--cert and --key must be supplied together")
    validation = _validate_pair(
        Path(args.cert),
        Path(args.key),
        settings,
        ca_path=Path(args.ca) if has_ca else None,
        label="TLS candidate",
        store=False,
    )
    _print_cert_summary(validation.info, validation.trust)
    print("TLS candidate valid.")
    return 0


def cmd_init(settings, args):
    require_root()
    has_cert = bool(getattr(args, "cert", None))
    has_key = bool(getattr(args, "key", None))
    has_ca = bool(getattr(args, "ca", None))
    if has_cert != has_key:
        _error("init requires both --cert and --key, or neither to generate")
    if has_ca and not has_cert:
        _error("--ca requires --cert and --key")
    _assert_fresh_store(settings)
    with _exclusive_lock(settings, create=True):
        _assert_fresh_store(settings)
        if has_cert:
            cert_bytes = _cert_bytes_from_input(args.cert, "TLS certificate")
            key_bytes = _key_bytes_from_input(args.key, "TLS private key")
            ca_bytes = _ca_bytes_from_input(args.ca, "TLS CA") if has_ca else None
            config_bytes = _render_instance_conf(settings)
            with _candidate_stage(
                settings, cert_bytes, key_bytes, ca_bytes, config_bytes, "TLS certificate"
            ) as candidate:
                try:
                    os.rename(candidate.stage, settings.active)
                except OSError as exc:
                    _error("could not install the initial TLS pair: %s" % (exc.strerror or exc))
                validation = candidate.validation
                _fsync_dir(settings.store_root)
        else:
            stage = Path(tempfile.mkdtemp(prefix=".stage-", dir=str(settings.store_root)))
            os.chmod(stage, 0o700)
            try:
                cert_bytes, key_bytes = _generate_self_signed(stage, settings)
                config_bytes = _render_instance_conf(settings)
                _write_new_file(stage / "instance.conf", config_bytes, 0o644)
                parsed = _validate_instance_conf_bytes(config_bytes)
                if parsed.host != settings.host or parsed.nginx_upload_mib != settings.nginx_upload_mib:
                    _error("generated instance.conf does not match the requested settings")
                validation = _validate_pair(
                    stage / "fullchain.pem",
                    stage / "key.pem",
                    settings,
                    label="generated self-signed certificate",
                    store=True,
                )
                try:
                    os.rename(stage, settings.active)
                except OSError as exc:
                    _error("could not install the generated TLS pair: %s" % (exc.strerror or exc))
                _fsync_dir(settings.store_root)
            finally:
                if stage.exists() or stage.is_symlink():
                    _remove_tree(stage)
        _secure_active_layout(settings)
    print("Initialized TLS store: %s" % settings.active)
    print("Active certificate SHA-256: %s" % validation.info.fingerprint)
    if validation.trust == "self-signed":
        print(
            "The active certificate is self-signed. Clients do not trust it by "
            "default; replace it with a CA-issued certificate."
        )
    return 0


def cmd_prepare(settings, args):
    if getattr(args, "check", False):
        _check_store_layout(settings)
        _check_active_layout(settings)
        _parse_instance_conf(settings.active / "instance.conf")
        validation = _validate_active(settings)
        print("TLS store is valid for %s." % settings.host)
        print("Active certificate SHA-256: %s" % validation.info.fingerprint)
        return 0
    require_root()
    with _exclusive_lock(settings, create=False):
        _secure_store_layout(settings)
        _secure_active_layout(settings)
        _validate_active(settings)
        config_bytes = _render_instance_conf(settings)
        parsed = _validate_instance_conf_bytes(config_bytes)
        if parsed.host != settings.host or parsed.nginx_upload_mib != settings.nginx_upload_mib:
            _error("generated instance.conf does not match the requested settings")
        _atomic_write_file(settings.active / "instance.conf", config_bytes, 0o644)
        _fsync_dir(settings.active)
    print(
        "TLS configuration prepared: server_name %s; client_max_body_size %dm."
        % (settings.server_name, settings.nginx_upload_mib)
    )
    return 0


def cmd_status(settings, args):
    print("SealForge TLS store (saved files only; the live proxy is not probed)")
    _print_settings(settings)
    if not settings.store_root.exists() and not settings.store_root.is_symlink():
        print("State:       not initialized")
        return 0
    damaged = []
    try:
        root_info = os.lstat(settings.store_root)
    except OSError as exc:
        print("State:       unreadable (%s)" % (exc.strerror or exc))
        return 0
    if stat.S_ISLNK(root_info.st_mode) or not stat.S_ISDIR(root_info.st_mode):
        print("State:       damaged (TLS store path is not a private directory)")
        return 0
    entries = []
    try:
        entries = _store_entries(settings.store_root)
    except OSError as exc:
        print("State:       unreadable (%s)" % (exc.strerror or exc))
        return 0
    recovery = []
    for entry in entries:
        if entry.name in STORE_ROOT_ENTRIES:
            continue
        if entry.name.startswith(RECOVERY_PREFIXES):
            recovery.append(entry.name)
            continue
        damaged.append("unexpected store entry %s" % entry.name)
    active_present = settings.active.exists() or settings.active.is_symlink()
    if active_present:
        try:
            _check_active_layout(settings)
            blocks = _certificate_pem_blocks(
                settings.active / "fullchain.pem", "active TLS certificate", store=True
            )
            info = _cert_info(blocks[0])
            config = _parse_instance_conf(settings.active / "instance.conf")
            print("Active cert: %s" % (settings.active / "fullchain.pem"))
            _print_cert_summary(
                info, "self-signed" if info.subject == info.issuer else "CA-issued"
            )
            print("Server name: %s" % config.server_name)
            print("Body limit:  %dm" % config.nginx_upload_mib)
            try:
                _check_file(settings.active / "key.pem")
                mode = stat.S_IMODE(os.lstat(settings.active / "key.pem").st_mode)
                print("Private key: present (mode %04o)" % mode)
            except TlsError as exc:
                damaged.append(str(exc))
            ca_path = settings.active / "ca.pem"
            print("Private CA:  %s" % ("present" if ca_path.exists() else "absent"))
        except TlsError as exc:
            damaged.append(str(exc))
    else:
        print("Active pair: absent")
    if settings.pending.exists():
        try:
            _check_pending_layout(settings)
            print("Pending CSR: present")
        except TlsError as exc:
            damaged.append(str(exc))
    else:
        print("Pending CSR: absent")
    if settings.previous.exists():
        try:
            _check_previous_layout(settings)
            print("Previous:    present")
        except TlsError as exc:
            damaged.append(str(exc))
    else:
        print("Previous:    absent")
    for name in recovery:
        print("Recovery:    %s" % name)
    if not active_present and settings.previous.exists():
        damaged.append("active pair is missing after an interrupted switch")
    if damaged:
        print("State:       damaged")
        for item in damaged:
            print("Problem:     %s" % item)
        if not active_present and settings.previous.exists():
            print("Recovery:    run rollback to restore the previous pair")
    elif active_present:
        print("State:       initialized")
    else:
        print("State:       not initialized")
    return 0


def _generate_csr(stage, settings):
    key_path = stage / "key.pem"
    csr_path = stage / "request.csr"
    san = ("IP:%s" if settings.is_ip else "DNS:%s") % settings.host
    result = _openssl(
        [
            "req",
            "-new",
            "-newkey",
            "rsa:3072",
            "-sha256",
            "-nodes",
            "-keyout",
            str(key_path),
            "-out",
            str(csr_path),
            "-subj",
            "/CN=%s" % settings.host,
            "-addext",
            "subjectAltName=%s" % san,
        ],
        check=False,
    )
    if result.returncode != 0:
        detail = _sanitize_output(result.stderr) or "generation failed"
        _error("CSR generation failed: %s" % detail)
    os.chmod(key_path, 0o600)
    os.chmod(csr_path, 0o644)
    return key_path, csr_path


def cmd_csr(settings, args):
    require_root()
    with _exclusive_lock(settings, create=False):
        _check_store_layout(settings)
        _check_active_layout(settings)
        config = _parse_instance_conf(settings.active / "instance.conf")
        if config.host != settings.host:
            _error(
                "active instance.conf host '%s' does not match the requested host '%s'; "
                "run prepare or rotate the certificate first" % (config.host, settings.host)
            )
        stage = Path(tempfile.mkdtemp(prefix=".stage-", dir=str(settings.store_root)))
        os.chmod(stage, 0o700)
        try:
            key_path, csr_path = _generate_csr(stage, settings)
            key_bytes = _read_store_file(key_path, "pending private key")
            _validate_key_pem(key_bytes, "pending private key")
            _validate_csr(
                csr_path,
                key_path,
                "pending CSR",
                store=True,
                expected_host=settings.host,
                expected_is_ip=settings.is_ip,
            )
            old_pending = None
            if settings.pending.exists():
                old_pending = _unique_path(settings.store_root, ".pending-old-")
                os.rename(settings.pending, old_pending)
            try:
                os.rename(stage, settings.pending)
            except OSError as exc:
                if old_pending is not None:
                    try:
                        os.rename(old_pending, settings.pending)
                    except OSError:
                        pass
                _error("could not store the pending CSR: %s" % (exc.strerror or exc))
            _secure_pending_layout(settings)
            if old_pending is not None:
                _remove_tree(old_pending)
            _fsync_dir(settings.store_root)
            csr_output = _read_store_file(
                settings.pending / "request.csr", "pending CSR"
            )
        finally:
            if stage.exists() or stage.is_symlink():
                _remove_tree(stage)
    sys.stdout.write(csr_output.decode("ascii"))
    return 0


def cmd_import(settings, args):
    require_root()
    if not getattr(args, "cert", None) or not getattr(args, "key", None):
        _error("import requires --cert and --key")
    ca_path = getattr(args, "ca", None)
    with _exclusive_lock(settings, create=False):
        _check_store_layout(settings)
        _check_active_layout(settings)
        cert_bytes = _cert_bytes_from_input(args.cert, "TLS certificate")
        key_bytes = _key_bytes_from_input(args.key, "TLS private key")
        ca_bytes = _ca_bytes_from_input(ca_path, "TLS CA") if ca_path else None
        config_bytes = _render_instance_conf(settings)
        with _candidate_stage(
            settings, cert_bytes, key_bytes, ca_bytes, config_bytes, "TLS certificate"
        ) as candidate:
            fingerprint = _activate_candidate(settings, candidate)
    print("Active TLS certificate replaced: %s" % fingerprint)
    return 0


def cmd_install_response(settings, args):
    require_root()
    if getattr(args, "key", None):
        _error("install-response uses the pending private key; do not pass --key")
    if not getattr(args, "cert", None):
        _error("install-response requires --cert")
    ca_path = getattr(args, "ca", None)
    with _exclusive_lock(settings, create=False):
        _check_store_layout(settings)
        _check_active_layout(settings)
        _check_pending_layout(settings, required=True)
        _validate_csr(
            settings.pending / "request.csr",
            settings.pending / "key.pem",
            "pending CSR",
            store=True,
            expected_host=settings.host,
            expected_is_ip=settings.is_ip,
        )
        cert_bytes = _cert_bytes_from_input(args.cert, "signed TLS certificate")
        key_bytes = _read_store_file(settings.pending / "key.pem", "pending private key")
        _validate_key_pem(key_bytes, "pending private key")
        ca_bytes = _ca_bytes_from_input(ca_path, "TLS CA") if ca_path else None
        config_bytes = _render_instance_conf(settings)
        with _candidate_stage(
            settings,
            cert_bytes,
            key_bytes,
            ca_bytes,
            config_bytes,
            "signed TLS certificate",
        ) as candidate:
            fingerprint = _activate_candidate(settings, candidate, pending_cleanup=True)
    print("Signed TLS certificate installed: %s" % fingerprint)
    return 0


def cmd_rollback(settings, args):
    require_root()
    with _exclusive_lock(settings, create=False):
        _check_store_layout(settings, allow_recovery=True)
        if not settings.previous.exists():
            _error("no previous TLS certificate to restore")
        fingerprint = _activate_previous(settings)
    print("Previous TLS certificate restored: %s" % fingerprint)
    return 0


def cmd_probe(settings, args):
    if not settings.store_root.exists() or settings.store_root.is_symlink():
        _error("TLS store is not initialized: %s" % settings.store_root)
    _check_store_layout(settings)
    _check_active_layout(settings)
    validation = _validate_active(settings)
    _probe_endpoint(
        settings,
        settings.host,
        validation.leaf_der,
        health=bool(getattr(args, "health", False)),
        quiet=False,
    )
    return 0


def _add_pair_options(parser, allow_key=True):
    parser.add_argument("--cert", metavar="ABS")
    if allow_key:
        parser.add_argument("--key", metavar="ABS")
    parser.add_argument("--ca", metavar="ABS")


def _build_parser():
    parser = argparse.ArgumentParser(
        prog="sealforge-tls.py",
        description="Manage the SealForge host TLS certificate store.",
    )
    parser.add_argument("--dir", metavar="ABS", help="deployment directory containing .env and tls/")
    parser.add_argument("--public-url", metavar="HTTPS_ORIGIN")
    parser.add_argument("--https-port", metavar="PORT")
    parser.add_argument("--upload-mib", metavar="MIB")
    parser.add_argument("--project-name", metavar="NAME")
    parser.add_argument("--source", choices=("local", "hub"))
    parser.add_argument("--usb", action="store_true")

    commands = parser.add_subparsers(dest="command", required=True)

    validate = commands.add_parser("validate", help="validate settings or a candidate pair")
    _add_pair_options(validate)

    init = commands.add_parser("init", help="initialize a fresh TLS store")
    _add_pair_options(init)

    prepare = commands.add_parser("prepare", help="validate and render instance.conf")
    prepare.add_argument("--check", action="store_true", help="validate without writing")

    commands.add_parser("status", help="report saved TLS store state")

    commands.add_parser("csr", help="create one pending key and print its CSR")

    import_command = commands.add_parser("import", help="install a supplied certificate and key")
    _add_pair_options(import_command)

    response = commands.add_parser(
        "install-response", help="install a CA response for the pending CSR"
    )
    _add_pair_options(response, allow_key=False)

    commands.add_parser("rollback", help="restore the previous certificate pair")

    probe = commands.add_parser("probe", help="verify the live proxy TLS endpoint")
    probe.add_argument("--health", action="store_true", help="also require the /health result")

    return parser


def main(argv=None):
    parser = _build_parser()
    args = parser.parse_args(argv)
    handlers = {
        "validate": cmd_validate,
        "init": cmd_init,
        "prepare": cmd_prepare,
        "status": cmd_status,
        "csr": cmd_csr,
        "import": cmd_import,
        "install-response": cmd_install_response,
        "rollback": cmd_rollback,
        "probe": cmd_probe,
    }
    try:
        settings = _load_settings(args, require_directory=True)
        return handlers[args.command](settings, args)
    except TlsError as exc:
        print("sealforge-tls: %s" % exc, file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("sealforge-tls: interrupted", file=sys.stderr)
        return 130


if __name__ == "__main__":
    sys.exit(main())
