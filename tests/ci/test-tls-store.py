#!/usr/bin/env python3
"""Offline fixture tests for the host TLS certificate store helper.

These tests never need root, Docker or a live proxy.  Privilege-only checks and
the two container calls are patched in this test process; the product has no
bypass switch.  Certificates and keys are generated with the host openssl.
"""

import contextlib
import importlib.util
import io
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import Mock, patch


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location(
    "sealforge_tls", ROOT / "deploy" / "scripts" / "sealforge-tls.py"
)
tls = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(tls)


def openssl(*args):
    subprocess.run(
        ["openssl"] + [str(item) for item in args],
        check=True,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.PIPE,
    )


class Certificate:
    def __init__(self, key, cert, csr=None):
        self.key = Path(key)
        self.cert = Path(cert)
        self.csr = Path(csr) if csr else None


class StoreTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.work = Path(self.temporary.name)
        self.deployment = self.work / "deploy"
        self.deployment.mkdir()
        self.ca = self.make_ca()
        self.probe = Mock(return_value="Healthy")
        self.patches = [
            patch.object(tls, "require_root", lambda: None),
            patch.object(tls, "_assert_trusted_ancestors", lambda directory: None),
            patch.object(tls, "_assert_project_recipe", lambda settings: None),
            patch.object(tls, "_compose_stop_nginx", lambda settings: None),
            patch.object(tls, "_compose_recreate_nginx", lambda settings: None),
            patch.object(tls, "_probe_endpoint", self.probe),
        ]
        for item in self.patches:
            item.start()
            self.addCleanup(item.stop)

    def run_cli(self, *args):
        stdout = io.StringIO()
        stderr = io.StringIO()
        with contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            code = tls.main([str(item) for item in args])
        return code, stdout.getvalue(), stderr.getvalue()

    def make_ca(self, name="test-root"):
        key = self.work / (name + ".key")
        cert = self.work / (name + ".pem")
        openssl(
            "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "30",
            "-subj", "/CN=%s" % name, "-keyout", key, "-out", cert,
            "-addext", "basicConstraints=critical,CA:TRUE",
            "-addext", "keyUsage=critical,keyCertSign,cRLSign",
        )
        return Certificate(key, cert)

    def issue(self, name, san, ca=None, eku="serverAuth", days="30"):
        ca = ca or self.ca
        key = self.work / (name + ".key")
        csr = self.work / (name + ".csr")
        ext = self.work / (name + ".ext")
        cert = self.work / (name + ".pem")
        openssl(
            "req", "-new", "-newkey", "rsa:2048", "-nodes",
            "-subj", "/CN=%s" % name, "-keyout", key, "-out", csr,
        )
        ext.write_text(
            "subjectAltName=%s\n"
            "extendedKeyUsage=%s\n"
            "basicConstraints=critical,CA:FALSE\n"
            "keyUsage=critical,digitalSignature,keyEncipherment\n"
            % (san, eku),
            encoding="ascii",
        )
        openssl(
            "x509", "-req", "-in", csr, "-CA", ca.cert, "-CAkey", ca.key,
            "-CAcreateserial", "-days", days, "-sha256", "-extfile", ext,
            "-out", cert,
        )
        return Certificate(key, cert, csr)

    def sign_csr(self, csr, san, ca=None, days="30"):
        ca = ca or self.ca
        ext = self.work / "response.ext"
        cert = self.work / "response.pem"
        ext.write_text(
            "subjectAltName=%s\n"
            "extendedKeyUsage=serverAuth\n"
            "basicConstraints=critical,CA:FALSE\n"
            "keyUsage=critical,digitalSignature,keyEncipherment\n" % san,
            encoding="ascii",
        )
        openssl(
            "x509", "-req", "-in", csr, "-CA", ca.cert, "-CAkey", ca.key,
            "-CAcreateserial", "-days", days, "-sha256", "-extfile", ext,
            "-out", cert,
        )
        return cert

    def init(self, *extra, directory=None):
        deployment = Path(directory or self.deployment)
        code, out, err = self.run_cli("--dir", deployment, *extra, "init")
        self.assertEqual(0, code, err)
        return deployment / "tls" / "active"

    def active_fingerprint(self, deployment=None):
        deployment = Path(deployment or self.deployment)
        pem = (deployment / "tls" / "active" / "fullchain.pem").read_bytes()
        return tls._cert_info(pem).fingerprint

    def active_pem(self, deployment=None):
        deployment = Path(deployment or self.deployment)
        return (deployment / "tls" / "active" / "fullchain.pem").read_bytes()

    def assert_secure_store(self, deployment=None):
        deployment = Path(deployment or self.deployment)
        root = deployment / "tls"
        self.assertEqual(0o700, root.stat().st_mode & 0o777)
        self.assertEqual(0o700, (root / "active").stat().st_mode & 0o777)
        self.assertEqual(0o600, (root / "active" / "key.pem").stat().st_mode & 0o777)
        self.assertEqual(0o600, (root / ".lock").stat().st_mode & 0o777)

    # --- initialization ---------------------------------------------------
    def test_generated_identity_is_stable_and_repeat_init_is_refused(self):
        active = self.init("--public-url", "https://sealforge.test", "--upload-mib", "100")
        self.assertTrue((active / "fullchain.pem").is_file())
        self.assertTrue((active / "key.pem").is_file())
        self.assertEqual(
            "server_name sealforge.test;\nclient_max_body_size 105m;\n",
            (active / "instance.conf").read_text(encoding="ascii"),
        )
        self.assert_secure_store()
        info = tls._cert_info((active / "fullchain.pem").read_bytes())
        self.assertTrue(
            tls._san_entries_match(
                tls._parse_san_entries(info.san_text), "sealforge.test", False
            )
        )
        first = info.fingerprint
        code, out, err = self.run_cli("--dir", self.deployment, "init")
        self.assertNotEqual(0, code)
        self.assertIn("already initialized", err)
        self.assertEqual(first, self.active_fingerprint())

    def test_init_requires_a_complete_pair_and_never_generates_after_rejection(self):
        code, out, err = self.run_cli(
            "--dir", self.deployment, "init", "--cert", self.ca.cert
        )
        self.assertNotEqual(0, code)
        self.assertIn("both --cert and --key", err)
        self.assertFalse((self.deployment / "tls" / "active").exists())
        code, out, err = self.run_cli(
            "--dir", self.deployment, "init",
            "--cert", self.ca.cert, "--key", (self.work / "missing.key"),
        )
        self.assertNotEqual(0, code)
        self.assertFalse((self.deployment / "tls" / "active").exists())

    def test_env_values_are_read_literally_and_overridable(self):
        marker = self.work / "should-not-exist"
        (self.deployment / ".env").write_text(
            "SEALFORGE_PUBLIC_URL='https://env.sealforge.test'\n"
            "SEALFORGE_HTTPS_PORT=8443\n"
            "SEALFORGE_MAX_UPLOAD_SIZE=2048\n"
            "PKCS11_DIR=./pkcs11\n"
            "TRUST_DIR=./trust\n"
            "IGNORED=$(touch %s)\n" % marker,
            encoding="utf-8",
        )
        active = self.init()
        self.assertEqual(
            "server_name env.sealforge.test;\nclient_max_body_size 2053m;\n",
            (active / "instance.conf").read_text(encoding="ascii"),
        )
        self.assertFalse(marker.exists())
        code, out, err = self.run_cli("--dir", self.deployment, "validate")
        self.assertEqual(0, code, err)
        self.assertIn("https://env.sealforge.test", out)
        self.assertIn("8443", out)

        other = self.work / "override"
        other.mkdir()
        (other / ".env").write_text(
            "SEALFORGE_PUBLIC_URL=https://env.sealforge.test\n"
            "SEALFORGE_MAX_UPLOAD_SIZE=2048\n",
            encoding="ascii",
        )
        active = self.init(
            "--public-url", "https://flag.sealforge.test", "--upload-mib", "10",
            directory=other,
        )
        self.assertEqual(
            "server_name flag.sealforge.test;\nclient_max_body_size 15m;\n",
            (active / "instance.conf").read_text(encoding="ascii"),
        )

    def test_rejects_unsafe_or_ambiguous_public_origins(self):
        for origin in (
            "http://sealforge.test",
            "https://user:pass@sealforge.test",
            "https://sealforge.test/prefix",
            "https://sealforge.test?query=1",
            "https://sealforge.test#fragment",
            "https://2001:db8::1",
            "https://sealforge.test:0",
            "https://sealforge.test:65536",
            "https://sealforge.test:",
            "https://",
            " https://sealforge.test",
            "https://sealforge.test ",
            "https://sealforge.test\\evil",
        ):
            with self.subTest(origin=origin):
                code, out, err = self.run_cli(
                    "--dir", self.deployment, "--public-url", origin, "validate"
                )
                self.assertNotEqual(0, code)

    # --- candidate validation and import ---------------------------------
    def test_validate_candidate_and_reject_wrong_host_key_and_san(self):
        leaf = self.issue("sealforge", "DNS:sealforge.test")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", leaf.cert, "--key", leaf.key, "--ca", self.ca.cert,
        )
        self.assertEqual(0, code, err)
        fingerprint = tls._cert_info(leaf.cert.read_bytes()).fingerprint
        self.assertIn(fingerprint, out)
        self.assertIn("private CA", out)

        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://other.test",
            "validate", "--cert", leaf.cert, "--key", leaf.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("subjectAltName", err)

        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", leaf.cert, "--key", self.ca.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("do not match", err)

        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", leaf.cert, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("--cert and --key", err)

        wrong = self.issue("wrong", "DNS:wrong.test")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", wrong.cert, "--key", wrong.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("subjectAltName", err)

        no_san = self.issue("no-san", "DNS:unused.test")
        ext = self.work / "no-san.ext"
        ext.write_text(
            "extendedKeyUsage=serverAuth\nbasicConstraints=critical,CA:FALSE\n",
            encoding="ascii",
        )
        cert = self.work / "no-san-cert.pem"
        openssl(
            "x509", "-req", "-in", no_san.csr, "-CA", self.ca.cert,
            "-CAkey", self.ca.key, "-CAcreateserial", "-days", "30", "-sha256",
            "-extfile", ext, "-out", cert,
        )
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", cert, "--key", no_san.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("subjectAltName", err)

        client = self.issue("client", "DNS:sealforge.test", eku="clientAuth")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", client.cert, "--key", client.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("extendedKeyUsage", err)

        unordered = self.work / "unordered.pem"
        unordered.write_bytes(self.ca.cert.read_bytes() + leaf.cert.read_bytes())
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", unordered, "--key", leaf.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)

        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "validate", "--cert", leaf.cert, "--key", leaf.key,
        )
        self.assertNotEqual(0, code)
        self.assertIn("system CA", err)

    def test_import_activates_valid_pair_and_rollback_restores_previous(self):
        self.init("--public-url", "https://sealforge.test")
        generated = self.active_fingerprint()
        first = self.issue("first", "DNS:sealforge.test")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "import",
            "--cert", first.cert, "--key", first.key, "--ca", self.ca.cert,
        )
        self.assertEqual(0, code, err)
        first_fingerprint = tls._cert_info(first.cert.read_bytes()).fingerprint
        self.assertEqual(first_fingerprint, self.active_fingerprint())
        self.assertTrue((self.deployment / "tls" / "active" / "ca.pem").is_file())

        code, out, err = self.run_cli(
            "--dir", self.deployment, "import",
            "--cert", first.cert, "--key", self.ca.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertEqual(first_fingerprint, self.active_fingerprint())

        second = self.issue("second", "DNS:sealforge.test")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "import",
            "--cert", second.cert, "--key", second.key, "--ca", self.ca.cert,
        )
        self.assertEqual(0, code, err)
        second_fingerprint = tls._cert_info(second.cert.read_bytes()).fingerprint
        self.assertEqual(second_fingerprint, self.active_fingerprint())

        code, out, err = self.run_cli("--dir", self.deployment, "rollback")
        self.assertEqual(0, code, err)
        self.assertEqual(first_fingerprint, self.active_fingerprint())
        self.assertNotEqual(generated, first_fingerprint)

        code, out, err = self.run_cli("--dir", self.deployment, "rollback")
        self.assertNotEqual(0, code)

    def test_failed_candidate_probe_restores_and_verifies_the_previous_pair(self):
        self.init("--public-url", "https://sealforge.test")
        generated = self.active_fingerprint()
        leaf = self.issue("probe-failure", "DNS:sealforge.test")
        self.probe.side_effect = [tls.TlsError("candidate rejected"), None]
        code, out, err = self.run_cli(
            "--dir", self.deployment, "import",
            "--cert", leaf.cert, "--key", leaf.key, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertIn("previous certificate was restored", err)
        self.assertEqual(generated, self.active_fingerprint())
        self.probe.assert_any_call(
            unittest.mock.ANY, "sealforge.test", unittest.mock.ANY, quiet=True
        )

    def test_csr_round_trip_install_response_and_pending_cleanup(self):
        active = self.init("--public-url", "https://sealforge.test")
        leaf = self.issue("before", "DNS:sealforge.test")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "import",
            "--cert", leaf.cert, "--key", leaf.key, "--ca", self.ca.cert,
        )
        self.assertEqual(0, code, err)
        before = self.active_fingerprint()

        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test", "csr"
        )
        self.assertEqual(0, code, err)
        self.assertIn("BEGIN CERTIFICATE REQUEST", out)
        pending_key = self.deployment / "tls" / "pending" / "key.pem"
        pending_csr = self.deployment / "tls" / "pending" / "request.csr"
        self.assertTrue(pending_key.is_file())
        self.assertTrue(pending_csr.is_file())
        self.assertEqual(0o600, pending_key.stat().st_mode & 0o777)
        first_csr = out
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test", "csr"
        )
        self.assertEqual(0, code, err)
        self.assertNotEqual(first_csr, out)
        self.assertIn("DNS:sealforge.test", subprocess.run(
            ["openssl", "req", "-in", str(pending_csr), "-noout", "-text"],
            check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        ).stdout.decode("utf-8", "replace"))

        response = self.sign_csr(pending_csr, "DNS:sealforge.test")
        other = self.issue("other-key", "DNS:sealforge.test")
        code, out, err = self.run_cli(
            "--dir", self.deployment, "install-response",
            "--cert", other.cert, "--ca", self.ca.cert,
        )
        self.assertNotEqual(0, code)
        self.assertTrue(pending_key.is_file())
        self.assertTrue(pending_csr.is_file())

        code, out, err = self.run_cli(
            "--dir", self.deployment, "install-response",
            "--cert", response, "--ca", self.ca.cert,
        )
        self.assertEqual(0, code, err)
        self.assertEqual(
            tls._cert_info(response.read_bytes()).fingerprint,
            self.active_fingerprint(),
        )
        self.assertFalse(pending_key.exists())
        self.assertFalse(pending_csr.exists())

        code, out, err = self.run_cli("--dir", self.deployment, "rollback")
        self.assertEqual(0, code, err)
        self.assertEqual(before, self.active_fingerprint())

    # --- store structure --------------------------------------------------
    def test_prepare_repairs_modes_and_rejects_links(self):
        active = self.init("--public-url", "https://sealforge.test")
        os.chmod(self.deployment / "tls", 0o755)
        os.chmod(active, 0o755)
        os.chmod(active / "key.pem", 0o644)
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test", "prepare"
        )
        self.assertEqual(0, code, err)
        self.assert_secure_store()

        hard_link = active / "ca.pem"
        os.link(active / "key.pem", hard_link)
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "prepare", "--check",
        )
        self.assertNotEqual(0, code)
        self.assertIn("hard-linked", err)
        hard_link.unlink()

        symlink = active / "ca.pem"
        symlink.symlink_to(self.ca.cert)
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "prepare", "--check",
        )
        self.assertNotEqual(0, code)
        self.assertIn("symbolic link", err)
        symlink.unlink()

        real_active = self.deployment / "tls" / "active-real"
        os.rename(active, real_active)
        active.symlink_to(real_active, target_is_directory=True)
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "prepare", "--check",
        )
        self.assertNotEqual(0, code)
        self.assertIn("symbolic link", err)

    def test_prepare_rewrites_only_the_whitelisted_directives(self):
        active = self.init(
            "--public-url", "https://sealforge.test", "--upload-mib", "10"
        )
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "--upload-mib", "200", "prepare",
        )
        self.assertEqual(0, code, err)
        self.assertEqual(
            "server_name sealforge.test;\nclient_max_body_size 205m;\n",
            (active / "instance.conf").read_text(encoding="ascii"),
        )
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://other.test",
            "prepare", "--check",
        )
        self.assertNotEqual(0, code)

    def test_status_reports_saved_state_without_key_material(self):
        code, out, err = self.run_cli("--dir", self.deployment, "status")
        self.assertEqual(0, code, err)
        self.assertIn("not initialized", out)

        active = self.init("--public-url", "https://sealforge.test")
        key_bytes = (active / "key.pem").read_bytes()
        code, out, err = self.run_cli("--dir", self.deployment, "status")
        self.assertEqual(0, code, err)
        self.assertIn("State:       initialized", out)
        self.assertIn("SHA-256", out)
        self.assertNotIn("BEGIN PRIVATE KEY", out)
        self.assertNotIn(key_bytes.decode("ascii"), out)

    def test_ipv4_and_bracketed_ipv6_public_hosts(self):
        for index, (origin, host, server_name) in enumerate(
            (
                ("https://10.20.30.40", "10.20.30.40", "10.20.30.40"),
                ("https://[2001:db8::10]", "2001:db8::10", "[2001:db8::10]"),
                ("https://[2001:db8::10]:8443/", "2001:db8::10", "[2001:db8::10]"),
            )
        ):
            with self.subTest(origin=origin):
                deployment = self.work / ("ip-%d" % index)
                deployment.mkdir()
                active = self.init(
                    "--public-url", origin, "--https-port", "8443",
                    directory=deployment,
                )
                self.assertEqual(
                    "server_name %s;\nclient_max_body_size 1029m;\n" % server_name,
                    (active / "instance.conf").read_text(encoding="ascii"),
                )
                info = tls._cert_info((active / "fullchain.pem").read_bytes())
                entries = tls._parse_san_entries(info.san_text)
                self.assertTrue(tls._san_entries_match(entries, host, True))

    def test_probe_uses_saved_leaf_and_reports_health_separately(self):
        self.init("--public-url", "https://sealforge.test")
        self.probe.reset_mock()
        self.probe.return_value = "Healthy"
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "probe", "--health",
        )
        self.assertEqual(0, code, err)
        self.probe.assert_called_once()
        call = self.probe.call_args
        self.assertEqual("sealforge.test", call.args[1])
        self.assertTrue(call.kwargs["health"])
        expected = tls._first_cert_der(
            self.deployment / "tls" / "active" / "fullchain.pem",
            "active TLS certificate",
        )
        self.assertEqual(expected, call.args[2])

        self.probe.side_effect = tls.TlsError(
            "TLS was verified, but application health failed: status Unhealthy"
        )
        code, out, err = self.run_cli(
            "--dir", self.deployment, "--public-url", "https://sealforge.test",
            "probe", "--health",
        )
        self.assertNotEqual(0, code)
        self.assertIn("application health failed", err)


if __name__ == "__main__":
    unittest.main(verbosity=2)
