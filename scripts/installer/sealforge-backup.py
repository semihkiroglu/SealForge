#!/usr/bin/env python3
"""Private helper for the Linux SealForge TUI. Never run code from a backup."""

import argparse
import contextlib
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import platform
import re
import secrets
import shutil
import fcntl
import signal
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
from urllib.parse import urlsplit


STATE = ".sealforge-tui-state"
COMPOSE = "docker-compose.yml"
# certs/ holds CSR output only; the TLS certificate lives in its own volume.
HOST_DIRS = ("pkcs11", "trust")
VOLUMES = ("artifacts", "app-secrets", "dataprotection-keys", "pin-store")
WRITERS = ("nginx", "sealforge-web", "sealforge-worker-jsign")
DATA_MOUNTS = {
    "sealforge-web": {"/var/lib/sealforge/artifacts": "volumes/artifacts",
                      "/run/sealforge-secrets": "volumes/app-secrets",
                      "/var/lib/sealforge/dataprotection-keys": "volumes/dataprotection-keys"},
    "sealforge-worker-jsign": {"/var/lib/sealforge/artifacts": "volumes/artifacts",
                               "/run/sealforge-secrets": "volumes/app-secrets",
                               "/var/lib/sealforge/pin": "volumes/pin-store",
                               "/usr/lib/pkcs11": "host/pkcs11"},
    "sealforge-worker-ca-init": {"/etc/ssl/certs/sealforge": "host/trust"},
}
ENV_KEYS = (
    "POSTGRES_USER", "POSTGRES_PASSWORD", "WORKER_DB_PASSWORD", "APP_UID", "WORKER_MEM_LIMIT",
    "PKCS11_DIR", "TRUST_DIR", "SEALFORGE_PUBLIC_URL",
    "SEALFORGE_MAX_UPLOAD_SIZE",
    "SEALFORGE_IMAGE_VERSION", "SEALFORGE_WEB_IMAGE_DIGEST", "SEALFORGE_WORKER_IMAGE_DIGEST",
    "SEALFORGE_HTTPS_PORT",
)
PROJECT = re.compile(r"[a-z0-9][a-z0-9_-]{0,62}")
LITERAL = re.compile(r"[A-Za-z0-9_./:@%+=,-]*")
METADATA_LIMIT = 64 * 1024
DOCKER_SOCKET = "unix:///var/run/docker.sock"
HEALTHY = ("Healthy", "Degraded")
PROTECTOR = "volumes/app-secrets/sealforge_protector_key"
INTERNAL_SECRET = "volumes/app-secrets/Worker__InternalApiSecret"


class BackupError(Exception):
    pass


def require(condition, message):
    if not condition:
        raise BackupError(message)


def checked_directory(path):
    """Only use canonical directories whose ancestors a non-root user cannot replace."""
    path = Path(path)
    require(path.is_absolute() and path.resolve(strict=True) == path,
            "Use an absolute path without symbolic links.")
    for parent in (path, *path.parents):
        info = parent.stat()
        require(stat.S_ISDIR(info.st_mode) and info.st_uid == 0 and not info.st_mode & 0o022,
                "Select a directory controlled by root.")
    return path


@contextlib.contextmanager
def open_regular(path, *, trusted=False):
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
        info = os.fstat(stream.fileno())
        require(stat.S_ISREG(info.st_mode), "Expected a regular file.")
        if trusted:
            require(info.st_uid == 0 and not info.st_mode & 0o022, "Deployment files must be controlled by root.")
        yield stream


def read_small(stream):
    data = stream.read(METADATA_LIMIT + 1)
    require(len(data) <= METADATA_LIMIT, "Backup metadata is too large.")
    return data


def settings(data, allowed):
    """Parse TUI-written literals only. Never source a dotenv or a state file."""
    values = {}
    for line in data.decode("utf-8").split("\n"):
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        key, separator, value = line.partition("=")
        require(separator and key in allowed and key not in values, "Unsupported deployment settings.")
        if not LITERAL.fullmatch(value):
            require(len(value) > 1 and value.startswith("'") and value.endswith("'")
                    and "'" not in value[1:-1] and value.isprintable(),
                    "Unsupported deployment setting value.")
            value = value[1:-1]
        values[key] = value
    return values


def recipe(source, usb):
    require(source in ("local", "hub") and type(usb) is bool, "Unsupported Compose selection.")
    files = [COMPOSE]
    if source == "hub":
        files.append("docker-compose.prod.yml")
    if usb:
        files.append("docker-compose.usb.yml")
    return files


def read_manifest(data):
    manifest = json.loads(data)
    require(isinstance(manifest, dict) and manifest.get("format") == 1
            and manifest.get("postgres") == 16, "Unsupported backup format or PostgreSQL version.")
    project = manifest.get("project")
    require(isinstance(project, str) and PROJECT.fullmatch(project), "Invalid backup project name.")
    require(manifest.get("arch") in ("aarch64", "x86_64"), "Unsupported backup platform.")
    files = recipe(manifest.get("source"), manifest.get("usb"))
    require(isinstance(manifest.get("compose"), dict) and set(manifest["compose"]) == set(files)
            and all(isinstance(value, str) and re.fullmatch(r"[0-9a-f]{64}", value)
                    for value in manifest["compose"].values()), "Invalid Compose manifest.")
    return manifest


def bundle_roots():
    return {*(f"host/{name}" for name in HOST_DIRS), "host/tls", *(f"volumes/{name}" for name in VOLUMES)}


def write_member(archive, name, data):
    member = tarfile.TarInfo(name)
    member.size = len(data)
    archive.addfile(member, io.BytesIO(data))


def collect_tree(root, prefix, keep_owner):
    def walk(path, name):
        require(len(name) <= 4096 and name.isprintable(), "A selected directory contains an unsupported file name.")
        info = path.lstat()
        if stat.S_ISLNK(info.st_mode) and not keep_owner:
            resolved = path.resolve(strict=True)
            require(resolved.is_relative_to(root) and resolved.is_file(),
                    "Host symlinks must point to files inside the selected directory.")
            path, info = resolved, resolved.stat()
        member = tarfile.TarInfo(name)
        member.mode = stat.S_IMODE(info.st_mode) & 0o777
        if keep_owner:
            member.uid, member.gid = info.st_uid, info.st_gid
        if stat.S_ISDIR(info.st_mode):
            member.type = tarfile.DIRTYPE
            yield member, None
            for child in sorted(path.iterdir()):
                yield from walk(child, f"{name}/{child.name}")
        else:
            require(stat.S_ISREG(info.st_mode), "A selected directory contains an unsupported file type.")
            member.size = info.st_size
            yield member, path
    yield from walk(root, prefix)


# TLS allowlist for collect_tree filtering.
_TLS_ACTIVE = {"fullchain.pem", "key.pem", "ca.pem"}
_TLS_PENDING = {"key.pem", "request.csr"}
_TLS_CHILDREN = {"active", "previous", "pending", ".lock"}


def _collect_tls(root, prefix):
    """Collect only whitelisted TLS files; reject symlinks, hardlinks, and unknown names."""
    def walk(path, name):
        info = path.lstat()
        # Reject symlinks (including dangling) and hardlinks.
        require(not stat.S_ISLNK(info.st_mode), "host/tls must not contain symbolic links.")
        require(info.st_nlink == 1, "host/tls must not contain hardlinks.")
        member = tarfile.TarInfo(name)
        member.mode = stat.S_IMODE(info.st_mode) & 0o777
        if stat.S_ISDIR(info.st_mode):
            member.type = tarfile.DIRTYPE
            yield member, None
            for child in sorted(path.iterdir()):
                yield from walk(child, f"{name}/{child.name}")
        else:
            require(stat.S_ISREG(info.st_mode), "host/tls contains an unsupported file type.")
            member.size = info.st_size
            yield member, path
    # Yield the root directory entry.
    root_info = root.lstat()
    root_member = tarfile.TarInfo(prefix)
    root_member.mode = stat.S_IMODE(root_info.st_mode) & 0o777
    root_member.type = tarfile.DIRTYPE
    yield root_member, None
    for child in sorted(root.iterdir()):
        yield from walk(child, f"{prefix}/{child.name}")


def write_archive(stream, manifest, env, compose_files, dump, entries):
    with tarfile.open(fileobj=stream, mode="w|") as archive:
        write_member(archive, "manifest.json", json.dumps(manifest).encode())
        write_member(archive, "host/.env", env)
        for name, data in compose_files.items():
            write_member(archive, f"host/{name}", data)
        member = tarfile.TarInfo("database.dump")
        member.size = dump.seek(0, os.SEEK_END)
        dump.seek(0)
        archive.addfile(member, dump)
        for member, path in entries:
            if path is None:
                archive.addfile(member)
            else:
                with open_regular(path) as data:
                    archive.addfile(member, data)


def read_archive(stream, destination=None, dump=None):
    """Validate every entry without using tar's pathname, owner or link extraction."""
    roots = bundle_roots()
    seen = {"manifest.json"}
    directories = set()
    owners = []
    with tarfile.open(fileobj=stream, mode="r|") as archive:
        first = archive.next()
        require(first and first.name == "manifest.json" and first.isreg(), "Invalid backup manifest.")
        manifest = read_manifest(read_small(archive.extractfile(first)))
        compose_files = {f"host/{name}": digest for name, digest in manifest["compose"].items()}
        required = roots | set(compose_files) | {"host/.env", "database.dump", PROTECTOR, INTERNAL_SECRET}
        while (member := archive.next()) is not None:
            name = member.name
            path = PurePosixPath(name)
            require(len(seen) < 200_000 and name not in seen and len(name) <= 4096
                    and not path.is_absolute() and name == str(path) and ".." not in path.parts
                    and name.isprintable() and (member.type in (tarfile.REGTYPE, tarfile.AREGTYPE, tarfile.DIRTYPE))
                    and 0 <= member.uid < 2**31 and 0 <= member.gid < 2**31
                    and member.size >= 0 and (not member.isdir() or member.size == 0),
                    "Unsafe or duplicate backup member.")
            seen.add(name)
            if name == "host/.env" or name in compose_files:
                require(member.isreg(), "Invalid deployment settings entry.")
                data = read_small(archive.extractfile(member))
                if name == "host/.env":
                    env = settings(data, ENV_KEYS)
                else:
                    require(hashlib.sha256(data).hexdigest() == compose_files[name],
                            "Compose file does not match the backup manifest.")
                continue
            if name == "database.dump":
                require(member.isreg() and member.size > 5, "Missing PostgreSQL archive.")
                with archive.extractfile(member) as data:
                    header = data.read(5)
                    require(header == b"PGDMP", "Invalid PostgreSQL archive.")
                    if dump is not None:
                        dump.write(header)
                        shutil.copyfileobj(data, dump)
                continue
            root = "/".join(path.parts[:2])
            require(root in roots and (name != root or member.isdir()), "Unexpected backup member.")
            if name == "host/tls":
                # TLS allowlist enforcement: reject anything outside the whitelisted names.
                require(member.isdir(), "host/tls root entry must be a directory.")
                require(len(path.parts) == 2, "host/tls entries must be immediate children of host/tls.")
                require(not member.linkname, "host/tls must not contain symlinks.")
                child = path.parts[2]
                valid_children = {"active", "previous", "pending", ".lock"}
                require(child in valid_children, "Unexpected host/tls entry.")
                continue
            if name.startswith("host/tls/"):
                depth = len(path.parts)
                if depth == 3:
                    require(path.parts[2] in ("active", "previous", "pending"),
                            "host/tls subdirectory must be active, previous, or pending.")
                    require(member.isdir(), "host/tls subdirectory entry must be a directory.")
                    require(not member.linkname, "host/tls subdirectory must not be a symlink.")
                    continue
                if depth == 4:
                    parent = path.parts[2]
                    if parent == "active":
                        valid = {"fullchain.pem", "key.pem", "ca.pem"}
                    elif parent == "previous":
                        valid = {"fullchain.pem", "key.pem", "ca.pem"}
                    elif parent == "pending":
                        valid = {"key.pem", "request.csr"}
                    else:
                        valid = set()
                    require(path.parts[3] in valid, f"Unexpected file {path.parts[3]} in host/tls/{parent}/.")
                    require(member.isreg(), f"host/tls/{parent}/ entry must be a regular file.")
                    require(not member.linkname, "host/tls files must not be symlinks.")
                    continue
                require(False, "Unexpected depth in host/tls entry.")
            if name in (PROTECTOR, INTERNAL_SECRET):
                require(member.isreg() and (member.size == 32 if name == PROTECTOR else member.size > 0),
                        "Required application key material is missing or invalid.")
            if name != root:
                require(str(path.parent) in directories, "Backup parent directory is missing.")
            if member.isdir():
                directories.add(name)
            if destination is not None:
                dest = destination(root) / Path(*path.parts[2:])
                if member.isdir():
                    if name != root or not dest.exists():
                        dest.mkdir(mode=0o700)
                    owners.append((dest, member, root.startswith("volumes/"), root.startswith("host/tls")))
                else:
                    require(shutil.disk_usage(dest.parent).free >= member.size,
                            "Not enough free space for the restore.")
                    with dest.open("xb") as out, archive.extractfile(member) as data:
                        shutil.copyfileobj(data, out)
                        apply_permissions(out.fileno(), member, root)
        require(required <= seen, "Required backup entries are missing.")
        # Validate TLS boundary: active cert+key required, previous must be complete pair or absent.
        tls_seen = [n for n in seen if n.startswith("host/tls/")]
        has_active = "host/tls/active" in seen
        has_active_key = "host/tls/active/key.pem" in seen
        has_active_cert = "host/tls/active/fullchain.pem" in seen
        require(has_active and has_active_key and has_active_cert,
                "host/tls/active directory must contain fullchain.pem and key.pem.")
        # optional previous: if any previous entry exists, require complete pair
        has_prev = "host/tls/previous" in seen
        if has_prev:
            has_prev_key = "host/tls/previous/key.pem" in seen
            has_prev_cert = "host/tls/previous/fullchain.pem" in seen
            require(has_prev_key and has_prev_cert,
                    "host/tls/previous must contain both key.pem and fullchain.pem if present.")
        # Drain tar's read-ahead as well as the pipe, so age authenticates the final chunk.
        while data := archive.fileobj.read(65536):
            require(not any(data), "Unexpected data after the backup archive.")
    for dest, member, keep_owner, is_tls in reversed(owners):
        if keep_owner:
            os.chown(dest, member.uid, member.gid)
        os.chmod(dest, 0o700 if is_tls else (member.mode & 0o777 if keep_owner else 0o755))
    return manifest, env


def apply_permissions(fd, member, root):
    if root.startswith("volumes/"):
        os.fchown(fd, member.uid, member.gid)
        os.fchmod(fd, member.mode & (0o700 if root != "volumes/artifacts" else 0o777))
    else:
        os.fchmod(fd, 0o600 if root == "host/tls" else 0o644)


@contextlib.contextmanager
def decrypted(path):
    with open_regular(path) as ciphertext, subprocess.Popen(
            ["age", "--decrypt"], stdin=ciphertext, stdout=subprocess.PIPE) as age:
        try:
            yield age.stdout
        except BaseException:
            if age.poll() is None:
                age.terminate()
            raise
        require(age.wait() == 0, "Backup decryption or authentication failed.")


def docker(*args, stdout=subprocess.PIPE, stdin=None, timeout=1800):
    env = {key: value for key, value in os.environ.items()
           if key not in ENV_KEYS and not key.startswith(("DOCKER_", "COMPOSE_"))}
    return subprocess.run(["docker", "--host", DOCKER_SOCKET, *args], stdin=stdin,
                          stdout=stdout, stderr=subprocess.DEVNULL, env=env, timeout=timeout)


def docker_text(*args):
    result = docker(*args, timeout=30)
    require(result.returncode == 0, "A local Docker inventory command failed.")
    return result.stdout.decode().strip()


class Stack:
    def __init__(self, directory, project, source, usb):
        require(PROJECT.fullmatch(project), "Invalid Compose project name.")
        self.directory, self.project, self.source, self.usb = directory, project, source, usb
        self.files = recipe(source, usb)

    @classmethod
    def installed(cls, directory):
        directory = checked_directory(directory)
        with open_regular(directory / STATE, trusted=True) as state_file:
            state = settings(read_small(state_file), ("PROJECT_NAME", "SOURCE", "USB", "HOTPLUG_INSTALLED"))
        require(state.get("USB") in ("true", "false"), "Invalid TUI state.")
        stack = cls(directory, state.get("PROJECT_NAME", ""), state.get("SOURCE"), state["USB"] == "true")
        for name in (*stack.files, ".env"):
            with open_regular(directory / name, trusted=True):
                pass
        return stack

    def compose(self, *args, stdout=subprocess.PIPE, stdin=None, timeout=1800):
        flags = ["--project-directory", str(self.directory), "--env-file", str(self.directory / ".env"),
                 "--project-name", self.project]
        for name in self.files:
            flags += ["-f", str(self.directory / name)]
        result = docker("compose", *flags, *args, stdout=stdout, stdin=stdin, timeout=timeout)
        require(result.returncode == 0, f"Compose {args[0]} failed for project {self.project}.")
        return result.stdout

    def validate_container_scope(self):
        ids = docker_text("ps", "-aq", "--filter", f"label=com.docker.compose.project={self.project}").splitlines()
        containers = json.loads(docker_text("inspect", *ids)) if ids else []
        for container in containers:
            labels = container["Config"]["Labels"]
            require(labels.get("com.docker.compose.project.working_dir") == str(self.directory)
                    and labels.get("com.docker.compose.project.config_files", "").split(",")
                    == [str(self.directory / name) for name in self.files],
                    "The project is running with a different directory or Compose selection.")
        return containers

    def running(self):
        return self.compose("ps", "--services", "--status", "running", timeout=30).decode().splitlines()

    def pg(self, command, *args, stdout=subprocess.PIPE, stdin=subprocess.DEVNULL, timeout=1800):
        # The shell fragment is fixed. No credentials or interpolated host values go in argv.
        if stdin != subprocess.DEVNULL:
            stdin.flush()  # Synchronize a buffered file's logical position with the child process FD.
        return self.compose("exec", "-T", "postgres", "sh", "-ec",
                            'tool=$1; shift; export PGPASSWORD="$POSTGRES_PASSWORD"; '
                            'exec "$tool" --no-password --host=127.0.0.1 '
                            '--username="$POSTGRES_USER" --dbname=sealforge "$@"',
                            "sealforge-backup", command, *args, stdout=stdout, stdin=stdin, timeout=timeout)

    def postgres16(self):
        # The image's initialization server listens only on a Unix socket.
        deadline = time.monotonic() + 30
        while True:
            try:
                version = self.pg("psql", "-XAt", "-v", "ON_ERROR_STOP=1", "-c", "SHOW server_version_num",
                                  timeout=5).strip()
                break
            except (BackupError, subprocess.TimeoutExpired):
                require(time.monotonic() < deadline, "PostgreSQL is not ready or did not accept its credentials.")
                time.sleep(1)
        require(version.isdigit() and int(version) // 10000 == 16, "PostgreSQL 16 is required.")

    def quiesce(self, running):
        ingress = [name for name in running if name in WRITERS[:2]]
        if ingress:
            self.compose("stop", "--timeout", "60", *ingress, timeout=150)
        if "sealforge-worker-jsign" in running:
            self.require_idle_jobs()
            self.compose("stop", "--timeout", "60", "sealforge-worker-jsign", timeout=90)
            self.require_idle_jobs()
        require(not set(self.running()).intersection(WRITERS), "The deployment still has running writers.")

    def require_idle_jobs(self):
        active = self.pg("psql", "-XAt", "-v", "ON_ERROR_STOP=1", "-c",
                         """SELECT count(*) FROM public.signing_jobs
                            WHERE "Status" IN ('Created', 'Queued', 'Processing', 'AwaitingAdminApproval')
                            OR "LeaseExpiresAt" > now()""", timeout=30).strip()
        require(active == b"0", "Signing work is pending. Settle the queue or pause an idle worker and retry.")


def compose_contents(directory, files):
    contents = {}
    for name in files:
        with open_regular(directory / name) as stream:
            contents[name] = read_small(stream)
    return contents


def volume_path(project, suffix):
    name = f"{project}_{suffix}"
    volume = json.loads(docker_text("volume", "inspect", name))[0]
    labels = volume["Labels"] or {}
    root = Path(docker_text("info", "--format", "{{.DockerRootDir}}")).resolve(strict=True)
    expected = checked_directory(root / "volumes" / name) / "_data"
    require(volume["Driver"] == "local" and not volume["Options"]
            and labels.get("com.docker.compose.project") == project
            and labels.get("com.docker.compose.volume") == suffix
            and Path(volume["Mountpoint"]).resolve(strict=True) == expected
            and expected.is_dir(), "Unsupported Docker volume layout.")
    return expected


def verify_recipe(manifest, directory):
    contents = compose_contents(directory, tuple(manifest["compose"]))
    require(all(hashlib.sha256(data).hexdigest() == manifest["compose"][name]
                for name, data in contents.items()),
            "Compose files differ from the backup. Supply a trusted installer with the matching recipe.")
    return contents


def verify_mounts(containers, paths):
    matched = set()
    nginx_mount_found = False
    for container in containers:
        service = container["Config"]["Labels"].get("com.docker.compose.service")
        if service not in DATA_MOUNTS:
            continue
        mounts = {mount["Destination"]: mount for mount in container["Mounts"]
                  if mount.get("Source")}
        require(all(mounts.get(destination)["Source"] == str(paths[root]) for destination, root in DATA_MOUNTS[service].items()),
                "The running containers use different data mounts than the TUI settings.")
        matched.add(service)
        # Check for nginx TLS mount on this container
        if service == "sealforge-web":
            nginx_mount = mounts.get("/etc/nginx/sealforge-tls")
            if nginx_mount:
                nginx_mount_found = True
                require(nginx_mount.get("Type") == "bind", "nginx TLS mount must be a bind mount.")
                require(nginx_mount.get("RW") is False, "nginx TLS mount must be read-only.")
                require(Path(nginx_mount["Source"]).resolve() == paths["host/tls"] / "active",
                        "nginx TLS mount source must resolve to host/tls/active.")
    require(set(WRITERS) <= matched, "The deployment is missing a managed application container.")
    require(nginx_mount_found, "The deployment is missing a nginx TLS bind mount at /etc/nginx/sealforge-tls.")


def create(source, target, installer):
    stack = Stack.installed(source)
    target = Path(target)
    checked_directory(target.parent)
    require(not target.is_relative_to(stack.directory), "Write the backup outside the installation directory.")
    require(not target.exists() and not target.is_symlink(), "Backup output already exists.")
    containers = stack.validate_container_scope()
    with open_regular(stack.directory / ".env") as source_env:
        env = read_small(source_env)
    values = settings(env, ENV_KEYS)
    compose_files = compose_contents(stack.directory, stack.files)
    require(compose_files == compose_contents(installer, stack.files),
            "This deployment uses a different Compose recipe than the installer.")
    manifest = {
        "format": 1, "postgres": 16, "arch": platform.machine(), "project": stack.project,
        "source": stack.source, "usb": stack.usb,
        "compose": {name: hashlib.sha256(data).hexdigest() for name, data in compose_files.items()},
    }
    paths = {}
    tls_dir = stack.directory / "host" / "tls"
    tls_path = checked_directory(tls_dir)
    require(tls_path != Path("/") and not stack.directory.is_relative_to(tls_path),
            "Select dedicated certificate, trust, and PKCS#11 directories.")
    require(not target.is_relative_to(tls_path), "Write the backup outside the selected host directories.")
    paths["host/tls"] = tls_path
    for name in HOST_DIRS:
        path = stack.directory / values.get({"pkcs11": "PKCS11_DIR", "trust": "TRUST_DIR"}.get(name, ""),
                                            f"./{name}")
        path = checked_directory(path)
        require(path != Path("/") and not stack.directory.is_relative_to(path),
                "Select dedicated certificate, trust, and PKCS#11 directories.")
        require(not target.is_relative_to(path), "Write the backup outside the selected host directories.")
        paths[f"host/{name}"] = path
    for name in VOLUMES:
        paths[f"volumes/{name}"] = volume_path(stack.project, name)
    verify_mounts(containers, paths)
    for name, size in (("sealforge_protector_key", 32), ("Worker__InternalApiSecret", None)):
        with open_regular(paths["volumes/app-secrets"] / name) as secret:
            length = os.fstat(secret.fileno()).st_size
            require(length == size if size is not None else length > 0,
                    "Required application key material is missing or invalid.")
    running = stack.running()
    require("postgres" in running, "The source database must be running.")
    stack.postgres16()
    with tempfile.NamedTemporaryFile(dir=target.parent, prefix=".sealforge-", delete=False) as encrypted:
        partial = Path(encrypted.name)
        try:
            with subprocess.Popen(["age", "--passphrase"], stdin=subprocess.PIPE, stdout=encrypted) as age:
                try:
                    stack.quiesce(running)
                    with tempfile.TemporaryFile(dir=target.parent) as dump:
                        stack.pg("pg_dump", "--format=custom", "--no-owner", "--no-acl", stdout=dump)
                        tls_lock = tls_path / ".lock"
                        # Shared lock must encompass actual encrypted archive WRITE, not just inventory.
                        with open(tls_lock, "a") as tls_lock_file:
                            fcntl.flock(tls_lock_file.fileno(), fcntl.LOCK_SH | fcntl.LOCK_NB)
                            try:
                                tls_entries = [e for e in _collect_tls(tls_path, "host/tls")]
                                # Omit a genuinely incomplete obsolete previous on disk.
                                prev_dir = tls_path / "previous"
                                if prev_dir.is_dir():
                                    prev_key = prev_dir / "key.pem"
                                    prev_cert = prev_dir / "fullchain.pem"
                                    if not (prev_key.is_file() and prev_cert.is_file()):
                                        tls_entries = [e for e in tls_entries
                                                       if not e[0].name.startswith("host/tls/previous/")]
                                entries = [entry for root, path in paths.items()
                                           for entry in collect_tree(path, root, root.startswith("volumes/"))]
                                entries.extend(tls_entries)
                                require(len(entries) + len(compose_files) + 3 <= 200_000,
                                        "The selected files exceed the supported archive member count.")
                                require(shutil.disk_usage(target.parent).free >= dump.seek(0, os.SEEK_END)
                                        + sum(member.size + 1024 for member, _ in entries) + 64 * 1024,
                                        "Not enough free space for the backup.")
                                write_archive(age.stdin, manifest, env, compose_files, dump, entries)
                            finally:
                                fcntl.flock(tls_lock_file.fileno(), fcntl.LOCK_UN)
                    age.stdin.close()
                    require(age.wait() == 0, "Backup encryption failed.")
                    encrypted.flush()
                    os.fsync(encrypted.fileno())
                    os.link(partial, target)
                    print(f"Encrypted backup written to {target}.", flush=True)
                finally:
                    if age.poll() is None:
                        age.terminate()
                    resume = [name for name in running if name in WRITERS]
                    if resume:
                        stack.compose("start", *resume, timeout=120)
        finally:
            partial.unlink(missing_ok=True)


def write_deployment(stage, stack, values):
    values.update(PKCS11_DIR="./pkcs11", TRUST_DIR="./trust")
    with (stage / ".env").open("x") as output:
        for key, value in values.items():
            literal = value if LITERAL.fullmatch(value) else f"'{value}'"
            output.write(f"{key}={literal}\n")
    with (stage / STATE).open("x") as output:
        output.write(f"PROJECT_NAME={stack.project}\nSOURCE={stack.source}\n"
                     f"USB={str(stack.usb).lower()}\nHOTPLUG_INSTALLED=false\n")


def copy_installer(installer, stage):
    # Only the independently trusted installer supplies executable content.
    for name in ("deploy", "scripts", "src"):
        shutil.copytree(installer / name, stage / name,
                        ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
    for name in ("Directory.Build.props", ".dockerignore", ".env.example", "LICENSE", "NOTICE",
                 "THIRD_PARTY_NOTICES.md", COMPOSE, "docker-compose.prod.yml", "docker-compose.usb.yml"):
        shutil.copyfile(installer / name, stage / name)


def prepare_images(stack, values):
    stack.compose("config", "--quiet", timeout=30)
    if stack.source == "hub":
        # Keep the same protected-register validation used by the installer.
        image_keys = [key for key in ENV_KEYS if key == "SEALFORGE_IMAGE_VERSION" or key.endswith("_DIGEST")]
        require(all(values.get(key) for key in image_keys), "Pinned image inputs are missing from the backup.")
        env = {**os.environ, **{key: values[key] for key in image_keys}}
        result = subprocess.run(["bash", str(stack.directory / "deploy/scripts/verify-production-images.sh")],
                                env=env, cwd=stack.directory, stdout=subprocess.DEVNULL,
                                stderr=subprocess.DEVNULL, timeout=120)
        require(result.returncode == 0, "Image version, digests or platform did not pass release preflight.")
        stack.compose("pull")
    else:
        stack.compose("pull", "postgres")
        stack.compose("build", "--pull")


def wait_health(url, host):
    for _ in range(30):
        result = subprocess.run(["curl", "--silent", "--fail", "--noproxy", "*",
                                 "--max-time", "3", "--header", f"Host: {host}", url],
                                stdout=subprocess.PIPE, timeout=5)
        if result.returncode == 0:
            try:
                if json.loads(result.stdout).get("status") in HEALTHY:
                    return
            except (ValueError, AttributeError):
                pass
        time.sleep(2)
    raise BackupError("Restored service did not report a healthy or degraded status.")


def activate(candidate, previous, dump, values, target):
    running = previous.running() if previous else []
    old_removed = candidate_started = False
    up = ("up", "-d", "--no-build", "--pull", "never")
    try:
        if previous:
            previous.quiesce(running)
            old_removed = True
            # Compose uses a fixed subnet and port. Release them, but keep every old volume.
            previous.compose("down", "--timeout", "60", timeout=180)
        candidate_started = True
        candidate.compose("pull", "postgres", "nginx", timeout=120)
        candidate.compose(*up, "--wait", "--wait-timeout", "60", "postgres", timeout=100)
        candidate.postgres16()
        dump.seek(0)
        candidate.pg("pg_restore", "--single-transaction", "--exit-on-error", "--no-owner", "--no-acl",
                     stdin=dump)
        public = urlsplit(values.get("SEALFORGE_PUBLIC_URL", "https://localhost"))
        candidate.compose(*up, "--wait", "--wait-timeout", "60", "sealforge-web", timeout=150)
        wait_health("http://172.30.0.3:8080/health", public.hostname)
        candidate.compose(*up, "--wait", "--wait-timeout", "60", "sealforge-worker-jsign", timeout=150)
        candidate.compose(*up, "nginx", timeout=120)
        tls_probe = subprocess.run(
            ["python3", "-I", str(target / "deploy" / "scripts" / "sealforge-tls.py"),
             "--dir", str(target), "probe", "--health"],
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=30)
        require(tls_probe.returncode == 0,
                f"TLS probe failed: {tls_probe.stderr.decode().strip()}")
        wait_health(f"https://127.0.0.1:{int(values.get('SEALFORGE_HTTPS_PORT', '443'))}/health",
                    public.hostname)
    except BaseException:
        if candidate_started:
            try:
                candidate.compose("down", "--timeout", "60", timeout=180)
            except (BackupError, OSError, subprocess.SubprocessError):
                raise BackupError(f"Could not stop candidate {candidate.project}. Stop it before starting the old stack.") from None
        if previous and running:
            try:
                if old_removed:
                    previous.compose(*up, "--no-deps", *running, timeout=180)
                else:
                    previous.compose("start", *running, timeout=120)
            except (BackupError, OSError, subprocess.SubprocessError):
                raise BackupError(f"Old volumes are intact, but {previous.project} needs a manual restart.") from None
        raise


def restore(backup, destination, installer, replace):
    previous = Stack.installed(replace) if replace else None
    if previous:
        previous.validate_container_scope()
    target = Path(destination)
    parent = checked_directory(target.parent)
    require(target != installer and not target.is_relative_to(installer)
            and not (previous and target.is_relative_to(previous.directory)), "Choose a separate deployment directory.")
    if target.exists():
        checked_directory(target)
        require(not any(target.iterdir()), "The restore destination must be empty.")
    require(not target.is_symlink(), "The restore destination cannot be a symbolic link.")
    staging = Path(tempfile.mkdtemp(prefix=".sealforge-restore-", dir=parent))
    paths = {}
    project = "sealforge-restored-" + secrets.token_hex(6)
    kept = False

    def allocate(root):
        if root not in paths:
            scope, name = root.split("/")
            if scope == "host":
                paths[root] = staging / name
            else:
                volume = f"{project}_{name}"
                require(volume not in docker_text("volume", "ls", "-q").splitlines(),
                        "A restore volume already exists.")
                docker_text("volume", "create", "--label", f"com.docker.compose.project={project}",
                            "--label", f"com.docker.compose.volume={name}", volume)
                created.append(volume)
                resolved = volume_path(project, name)
                require(not any(resolved.iterdir()), "A restore volume is not empty.")
                paths[root] = resolved
        return paths[root]

    created = []
    try:
        with tempfile.TemporaryFile(dir=parent) as dump:
            with decrypted(backup) as archive:
                manifest, values = read_archive(archive, allocate, dump)
            require(manifest["arch"] == platform.machine(), "Restore requires the original host architecture.")
            verify_recipe(manifest, installer)
            require(values.get("POSTGRES_USER") and values.get("POSTGRES_PASSWORD") and values.get("WORKER_DB_PASSWORD"),
                    "Database credentials are missing from the backup.")
            port = values.get("SEALFORGE_HTTPS_PORT", "443")
            public = urlsplit(values.get("SEALFORGE_PUBLIC_URL", "https://localhost"))
            require(port.isascii() and port.isdigit() and len(port) <= 5 and 1 <= int(port) <= 65535
                    and public.scheme == "https" and public.hostname, "Invalid HTTPS settings.")
            candidate = Stack(target, project, manifest["source"], manifest["usb"])
            print(f"Verified archive for {manifest['project']}. Restore to {target} ({project}).")
            if previous:
                print(f"Replace {previous.project}? Its directory and volumes will be kept.")
            print("Use only backups you trust. Review restored users, API clients and signing permissions.")
            with open("/dev/tty", "r", encoding="utf-8") as tty:
                print("Type RESTORE to continue: ", end="", flush=True)
                require(tty.readline().strip() == "RESTORE", "Restore cancelled.")
            copy_installer(installer, staging)
            write_deployment(staging, candidate, values)
            # rename refuses a non-empty destination. Do not replace deployment files one by one.
            staging.rename(target)
            kept = True
            prepare_images(candidate, values)
            # Prepare TLS boundary before stopping old or starting candidate DB.
            tls_prepare = subprocess.run(
                ["python3", "-I", str(target / "deploy" / "scripts" / "sealforge-tls.py"),
                 "--dir", str(target), "prepare"],
                stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=60)
            require(tls_prepare.returncode == 0,
                    f"TLS prepare failed: {tls_prepare.stderr.decode().strip()}")
            dump.seek(0)
            dump.flush()
            result = docker("run", "--rm", "--network", "none", "--pull", "never", "-i",
                            "postgres:16-alpine", "pg_restore", "--list",
                            stdin=dump, stdout=subprocess.DEVNULL, timeout=30)
            require(result.returncode == 0, "PostgreSQL archive validation failed.")
            activate(candidate, previous, dump, values, target)
            print(f"Restored SealForge at {target}. Start the manager with --dir {target}.")
    finally:
        if not kept:
            try:
                for volume in created:
                    try:
                        result = docker("volume", "rm", volume, timeout=30)
                        if result.returncode:
                            raise BackupError("Docker refused volume removal.")
                    except (BackupError, OSError, subprocess.SubprocessError):
                        print(f"Could not remove new restore volume {volume}.", file=sys.stderr)
            finally:
                shutil.rmtree(staging)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("create", "verify", "restore"))
    parser.add_argument("archive")
    parser.add_argument("--directory")
    parser.add_argument("--replace")
    args = parser.parse_args()
    os.umask(0o077)
    require(os.geteuid() == 0 and platform.system() == "Linux", "Run the TUI as root on Linux.")
    require(shutil.which("age"), "Install age from the host package manager, then retry.")
    installer = Path(__file__).resolve().parents[2]
    if args.action == "verify":
        with decrypted(args.archive) as archive:
            manifest, _ = read_archive(archive)
        print(f"Verified SealForge system backup for {manifest['project']} ({manifest['arch']}).")
    else:
        require(args.directory, "Select a deployment directory.")
        require(os.environ.get("DOCKER_HOST") in (None, "", DOCKER_SOCKET)
                and os.environ.get("DOCKER_CONTEXT") in (None, "", "default")
                and subprocess.check_output(["docker", "context", "show"], timeout=10).strip() == b"default",
                "System backup requires local Docker Engine.")
        if args.action == "create":
            create(args.directory, args.archive, installer)
        else:
            restore(args.archive, args.directory, installer, args.replace)


def interrupt(_signum, _frame):
    raise KeyboardInterrupt


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, interrupt)
    signal.signal(signal.SIGHUP, interrupt)
    try:
        main()
    except BackupError as error:
        sys.exit(f"System backup: {error}")
    except (OSError, ValueError, tarfile.TarError, subprocess.SubprocessError, KeyboardInterrupt):
        sys.exit("System backup: cancelled, unreadable archive, or a host operation failed.")
