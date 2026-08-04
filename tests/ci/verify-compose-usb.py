#!/usr/bin/env python3
"""Fail-closed contract checks for hardened CA init and USB token Compose wiring."""

from __future__ import annotations

import json
import os
import subprocess
import sys
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[2]
BASE = "docker-compose.yml"
PROD = "docker-compose.prod.yml"
USB = "docker-compose.usb.yml"
WORKER = "sealforge-worker-jsign"
CA_INIT = "sealforge-worker-ca-init"
PCSCD = "sealforge-pcscd"
WORKER_IMAGE_PREFIX = "docker.io/semihkiroglu/sealforge:worker-jsign-"

failures: list[str] = []


def compose_config(*files: str, profiles: tuple[str, ...] = ()) -> dict[str, Any]:
    command = ["docker", "compose"]
    for profile in profiles:
        command.extend(("--profile", profile))
    for file in files:
        command.extend(("-f", file))
    command.extend(("config", "--format", "json"))
    env = os.environ.copy()
    # Compose is fail-closed on secrets (SEC-W12/W1W2): ${VAR:?} interpolation
    # aborts when required variables are unset. Supply CI-only placeholders so
    # the structural contract checks can run. setdefault keeps any real env
    # values (e.g. local dev) intact.
    env.setdefault("POSTGRES_USER", "ci_probe_user")
    env.setdefault("POSTGRES_PASSWORD", "ci_probe_password")
    env.setdefault("WORKER_DB_PASSWORD", "ci_probe_worker_password")
    env.setdefault("INTERNAL_API_SECRET", "ci_probe_internal_secret")
    result = subprocess.run(
        command,
        cwd=ROOT,
        check=False,
        capture_output=True,
        text=True,
        env=env,
    )
    if result.returncode != 0:
        print(result.stderr, file=sys.stderr)
        raise SystemExit(
            f"docker compose config failed for {', '.join(files)} "
            f"with exit code {result.returncode}"
        )
    return json.loads(result.stdout)


def expect(condition: bool, message: str) -> None:
    if not condition:
        failures.append(message)


def service(config: dict[str, Any], name: str) -> dict[str, Any]:
    services = config.get("services", {})
    value = services.get(name)
    expect(isinstance(value, dict), f"missing service: {name}")
    return value if isinstance(value, dict) else {}


def volume(service_config: dict[str, Any], target: str) -> dict[str, Any]:
    for item in service_config.get("volumes", []):
        if item.get("target") == target:
            return item
    failures.append(f"missing volume target {target}")
    return {}


def has_all_cap_drop(service_config: dict[str, Any]) -> bool:
    return "ALL" in service_config.get("cap_drop", [])


def no_new_privileges(service_config: dict[str, Any]) -> bool:
    return "no-new-privileges:true" in service_config.get("security_opt", [])


def check_base(config: dict[str, Any]) -> None:
    worker = service(config, WORKER)
    ca_init = service(config, CA_INIT)
    pcscd = service(config, PCSCD)

    expect(worker.get("read_only") is True, "worker root filesystem must stay read-only")
    expect(has_all_cap_drop(worker), "worker must keep cap_drop: ALL")
    expect(no_new_privileges(worker), "worker must keep no-new-privileges:true")

    ca_store = volume(worker, "/etc/ssl/certs")
    expect(ca_store.get("type") == "volume", "worker CA store must be a named volume")
    expect(ca_store.get("read_only") is True, "worker CA store must be read-only")

    expect(
        ca_init.get("entrypoint") == ["/usr/local/bin/sealforge-import-trust.sh"],
        "CA init must override the image ENTRYPOINT with the one-shot import script",
    )
    expect(not ca_init.get("command"), "CA init must not pass the import script as dotnet arguments")
    expect(ca_init.get("user") == "0:0", "CA init must be the only root trust-import process")
    expect(ca_init.get("restart") == "no", "CA init must remain one-shot")
    expect(has_all_cap_drop(ca_init), "CA init must drop all capabilities")
    expect(no_new_privileges(ca_init), "CA init must set no-new-privileges:true")
    expect(ca_init.get("network_mode") == "none", "CA init must have no network namespace")

    expect(pcscd.get("profiles") == ["usb"], "pcscd must stay disabled without the USB override")
    expect(pcscd.get("network_mode") == "none", "pcscd must not have network access")
    expect(pcscd.get("user") == "0:0", "pcscd must use root owner bits without Linux capabilities")
    expect(pcscd.get("entrypoint") == ["/usr/sbin/pcscd"], "pcscd must run only the resource manager")
    expect(pcscd.get("command") == ["--foreground", "--disable-polkit"], "pcscd flags must stay explicit")
    expect(pcscd.get("read_only") is True, "pcscd root filesystem must be read-only")
    expect(has_all_cap_drop(pcscd), "pcscd must drop all capabilities")
    expect(no_new_privileges(pcscd), "pcscd must set no-new-privileges:true")
    expect(pcscd.get("privileged") is not True, "pcscd must never be privileged")


def check_usb(config: dict[str, Any]) -> None:
    worker = service(config, WORKER)
    pcscd = service(config, PCSCD)

    for name, item in config.get("services", {}).items():
        expect(item.get("privileged") is not True, f"USB stack service {name} must not be privileged")

    expect(not pcscd.get("profiles"), "USB override must activate pcscd without an extra CLI profile")
    expect(
        pcscd.get("device_cgroup_rules") == ["c 189:* rwm"],
        "pcscd device cgroup must contain only USB major 189",
    )

    devices = pcscd.get("devices", [])
    expect(
        len(devices) == 1
        and any(
            item.get("source") == "/dev/bus/usb"
            and item.get("target") == "/dev/bus/usb"
            and item.get("permissions") == "rwm"
            for item in devices
        ),
        "pcscd must map the hot-plug-safe /dev/bus/usb directory with rwm permissions",
    )
    expect(not worker.get("devices"), "signing worker must never receive a device mapping")
    expect(not worker.get("device_cgroup_rules"), "signing worker must not receive device cgroup rules")

    pcscd_socket = volume(pcscd, "/run/pcscd")
    worker_socket = volume(worker, "/run/pcscd")
    expect(pcscd_socket.get("source") == "pcscd-socket", "pcscd must own the shared socket volume")
    expect(pcscd_socket.get("read_only") is not True, "pcscd socket volume must be writable by pcscd")
    expect(worker_socket.get("source") == "pcscd-socket", "worker must mount the shared pcscd socket")
    expect(worker_socket.get("read_only") is True, "worker pcscd socket volume must be read-only")
    expect(
        {item.get("target") for item in pcscd.get("volumes", [])} == {"/run/pcscd"},
        "pcscd must not mount secrets, PKCS#11 middleware, trust, or artifacts",
    )

    dependencies = worker.get("depends_on", {})
    dependency = dependencies.get(PCSCD, {})
    expect(dependency.get("condition") == "service_healthy", "worker must wait for a healthy pcscd socket")
    expect(
        dependencies.get(CA_INIT, {}).get("condition") == "service_completed_successfully",
        "USB override must preserve the fail-closed CA init dependency",
    )
    expect(
        dependencies.get("postgres", {}).get("condition") == "service_healthy",
        "USB override must preserve the healthy PostgreSQL dependency",
    )
    expect(
        worker.get("environment", {}).get("PCSCLITE_CSOCK_NAME") == "/run/pcscd/pcscd.comm",
        "worker must use the sidecar's shared PC/SC socket",
    )


def check_production(config: dict[str, Any]) -> None:
    for name in (WORKER, CA_INIT, PCSCD):
        item = service(config, name)
        image = item.get("image", "")
        expect(image.startswith(WORKER_IMAGE_PREFIX), f"production {name} must use the published worker image")
        expect("build" not in item, f"production {name} must not retain a local build definition")


def check_production_without_usb(config: dict[str, Any]) -> None:
    expect(PCSCD not in config.get("services", {}), "production must not activate pcscd without USB override")
    for name in ("nginx", "sealforge-web", WORKER, CA_INIT):
        item = service(config, name)
        expect(bool(item.get("image")), f"production {name} must select a published image")
        expect("build" not in item, f"production {name} must not retain a local build definition")


base_without_usb = compose_config(BASE)
expect(PCSCD not in base_without_usb.get("services", {}), "pcscd must be inactive in the base stack")
base = compose_config(BASE, profiles=("usb",))
usb = compose_config(BASE, USB)
production = compose_config(BASE, PROD)
production_usb = compose_config(BASE, PROD, USB)

check_base(base)
check_usb(usb)
check_production_without_usb(production)
check_production(production_usb)

if failures:
    print("Compose security contract FAILED:", file=sys.stderr)
    for failure in failures:
        print(f"  - {failure}", file=sys.stderr)
    raise SystemExit(1)

print("Compose security contract passed (CA init, pcscd sidecar, USB passthrough, production images).")
