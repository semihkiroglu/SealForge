#!/usr/bin/env python3
"""Exercise the archive and restore boundary without the SealForge database."""

import contextlib
import hashlib
import importlib.util
import io
import os
from pathlib import Path
import secrets
import tarfile
import tempfile
import unittest
from unittest.mock import Mock, patch


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("backup", ROOT / "scripts/installer/sealforge-backup.py")
backup = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(backup)


class ArchiveTests(unittest.TestCase):
    def setUp(self):
        self.compose = {backup.COMPOSE: b"services: {}\n"}
        self.manifest = {
            "format": 1, "postgres": 16, "arch": "aarch64", "project": "fixture",
            "usb": False, "source": "local",
            "compose": {name: hashlib.sha256(data).hexdigest() for name, data in self.compose.items()},
        }
        self.env = b"POSTGRES_USER=fixture\nPKCS11_DIR='/opt/fixture files'\n"
        self.dump = b"PGDMP-synthetic-content"

    def archive(self, directory, extra=None, missing=None):
        entries = []
        for index, prefix in enumerate(sorted(backup.bundle_roots())):
            source = directory / f"src-{index}"
            source.mkdir()
            if prefix == "volumes/app-secrets":
                for name, content in (("sealforge_protector_key", b"a" * 32),
                                      ("Worker__InternalApiSecret", b"synthetic")):
                    (source / name).write_bytes(content)
                    (source / name).chmod(0o400)
            if prefix == "volumes/artifacts":
                (source / "job.bin").write_bytes(b"fixture artifact")
            if prefix == "host/tls":
                active = source / "active"
                active.mkdir()
                (active / "fullchain.pem").write_bytes(b"-----BEGIN CERTIFICATE-----\nfixture\n-----END CERTIFICATE-----\n")
                (active / "key.pem").write_bytes(b"-----BEGIN PRIVATE KEY-----\nfixture\n-----END PRIVATE KEY-----\n")
                (active / "ca.pem").write_bytes(b"-----BEGIN CERTIFICATE-----\nca fixture\n-----END CERTIFICATE-----\n")
            entries.extend(backup.collect_tree(source, prefix, keep_owner=True))
        if extra:
            entries.append(extra)
        data = io.BytesIO()
        backup.write_archive(data, self.manifest, self.env, self.compose, io.BytesIO(self.dump),
                             [entry for entry in entries if entry[0].name != missing])
        data.seek(0)
        return data

    def test_roundtrip_preserves_artifacts_keys_and_database_and_never_installs_compose_code(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            output = directory / "restore"
            output.mkdir()
            roots = {name: output / name.replace("/", "-") for name in backup.bundle_roots()}
            dump = io.BytesIO()
            manifest, settings = backup.read_archive(self.archive(directory), roots.__getitem__, dump)
            self.assertEqual("fixture", manifest["project"])
            self.assertEqual("/opt/fixture files", settings["PKCS11_DIR"])
            self.assertEqual(self.dump, dump.getvalue())
            self.assertEqual(b"fixture artifact", (roots["volumes/artifacts"] / "job.bin").read_bytes())
            key = roots["volumes/app-secrets"] / "sealforge_protector_key"
            self.assertEqual(b"a" * 32, key.read_bytes())
            self.assertEqual(0o400, key.stat().st_mode & 0o777)
            self.assertEqual([], list(output.glob("**/*.yml")))

    def test_rejects_unsafe_members(self):
        for name, member_type in (("../escaped", tarfile.REGTYPE),
                                  ("/tmp/escaped", tarfile.REGTYPE),
                                  ("volumes/artifacts/../escaped", tarfile.REGTYPE),
                                  ("volumes/artifacts/other", tarfile.LNKTYPE),
                                  ("host/tls", tarfile.DIRTYPE),
                                  ("host/tls/active", tarfile.DIRTYPE)):
            with self.subTest(name=name), tempfile.TemporaryDirectory() as temp:
                member = tarfile.TarInfo(name)
                member.type = member_type
                data = self.archive(Path(temp), extra=(member, None))
                with self.assertRaisesRegex(backup.BackupError, "Unexpected backup member|Unsafe or duplicate"):
                    backup.read_archive(data)

    def test_missing_protector_does_not_pass_verify(self):
        with tempfile.TemporaryDirectory() as temp:
            with self.assertRaisesRegex(backup.BackupError, "Required backup entries"):
                backup.read_archive(self.archive(Path(temp), missing=backup.PROTECTOR))

    def test_invalid_database_header_does_not_pass_verify(self):
        self.dump = b"not a PostgreSQL archive"
        with tempfile.TemporaryDirectory() as temp:
            with self.assertRaisesRegex(backup.BackupError, "Invalid PostgreSQL archive"):
                backup.read_archive(self.archive(Path(temp)))

    def test_compose_digest_must_match(self):
        self.compose[backup.COMPOSE] = b"changed"
        with tempfile.TemporaryDirectory() as temp:
            with self.assertRaisesRegex(backup.BackupError, "Compose file does not match"):
                backup.read_archive(self.archive(Path(temp)))

    def test_env_cannot_select_different_compose_files(self):
        self.env += b"COMPOSE_FILE=/tmp/not-approved.yml\n"
        with tempfile.TemporaryDirectory() as temp:
            with self.assertRaisesRegex(backup.BackupError, "Unsupported deployment settings"):
                backup.read_archive(self.archive(Path(temp)))

    def test_backup_still_rejects_unknown_settings(self):
        with self.assertRaisesRegex(backup.BackupError, "Unsupported deployment settings"):
            backup.settings(b"SEALFORGE_CERT_MAGIC=1\n", backup.ENV_KEYS)

    def test_recovery_relocates_host_mounts_and_keeps_secret_literals(self):
        with tempfile.TemporaryDirectory() as temp:
            stage = Path(temp)
            values = {"PKCS11_DIR": "/other/host", "TRUST_DIR": "/nowhere",
                      "POSTGRES_PASSWORD": "$fixture value"}
            stack = backup.Stack(stage, "fixture", "local", False)
            backup.write_deployment(stage, stack, values)
            env = backup.settings((stage / ".env").read_bytes(), backup.ENV_KEYS)
            self.assertEqual("$fixture value", env["POSTGRES_PASSWORD"])
            self.assertEqual("./pkcs11", env["PKCS11_DIR"])
            self.assertEqual("./trust", env["TRUST_DIR"])

    def test_restore_publishes_nothing_if_authentication_fails_after_staging(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            payload = self.archive(directory)

            @contextlib.contextmanager
            def invalid_ciphertext(_):
                yield payload
                raise backup.BackupError("Authentication failed")

            def volume_path(project, suffix):
                path = directory / f"{project}_{suffix}"
                path.mkdir()
                return path

            target = directory / "destination"
            with (patch.object(backup, "checked_directory", side_effect=Path),
                  patch.object(backup, "decrypted", side_effect=invalid_ciphertext),
                  patch.object(backup, "docker_text", return_value=""),
                  patch.object(backup, "docker", return_value=Mock(returncode=0)) as docker,
                  patch.object(backup, "volume_path", side_effect=volume_path),
                  patch.object(backup, "activate") as activate):
                with self.assertRaisesRegex(backup.BackupError, "Authentication failed"):
                    backup.restore("fixture.tar.age", target, ROOT, replace=None)
            self.assertFalse(target.exists())
            self.assertEqual([], list(directory.glob(".sealforge-restore-*")))
            self.assertEqual(len(backup.VOLUMES), docker.call_count)
            self.assertTrue(all(call.args[:2] == ("volume", "rm") for call in docker.call_args_list))
            activate.assert_not_called()


class RestoreOrderTests(unittest.TestCase):
    def test_failed_candidate_is_stopped_before_old_deployment_is_restarted(self):
        old = Mock(project="old")
        old.running.return_value = ["postgres", "nginx"]
        candidate = Mock(project="candidate")
        candidate.pg.side_effect = backup.BackupError("invalid dump")
        trace = Mock()
        trace.attach_mock(old, "old")
        trace.attach_mock(candidate, "candidate")
        with self.assertRaisesRegex(backup.BackupError, "invalid dump"):
            backup.activate(candidate, old, io.BytesIO(), {}, Path(tempfile.mkdtemp()))
        compose_events = [(call[0], call.args[0]) for call in trace.mock_calls if call[0].endswith(".compose")]
        self.assertEqual([("old.compose", "down"), ("candidate.compose", "pull"),
                          ("candidate.compose", "up"),
                          ("candidate.compose", "down"), ("old.compose", "up")], compose_events)
        pull_args = [call.args for call in trace.mock_calls
                     if call[0].endswith(".compose") and call[1] == "candidate" and call[2] == "pull"]
        self.assertIn(("candidate.compose", "pull", "postgres", "nginx"), pull_args)
        for call in old.compose.call_args_list:
            self.assertNotIn("--volumes", call.args)

    def test_public_health_failure_blocks_restore(self):
        candidate = Mock(project="candidate")
        target = Path(tempfile.mkdtemp())
        with patch.object(backup, "wait_health", side_effect=backup.BackupError("offline")):
            with self.assertRaisesRegex(backup.BackupError, "offline"):
                backup.activate(candidate, None, io.BytesIO(), {}, target)
        # nginx compose still runs (before TLS probe), but public health fails
        nginx_calls = [c for c in candidate.compose.call_args_list if "nginx" in str(c.args)]
        self.assertGreater(len(nginx_calls), 0)

    def test_tls_probe_timeout_is_120s(self):
        candidate = Mock(project="candidate")
        target = Path(tempfile.mkdtemp())
        target.joinpath("deploy", "scripts").mkdir(parents=True)
        target.joinpath("deploy", "scripts", "sealforge-tls.py").write_text("#!/usr/bin/env python3\n")
        tls_probe_result = Mock(returncode=0, stderr=Mock())

        with patch.object(backup, "subprocess") as mock_subprocess:
            mock_subprocess.run.return_value = tls_probe_result
            with patch.object(backup, "wait_health"):
                backup.activate(candidate, None, io.BytesIO(), {}, target)
            subprocess_calls = [c for c in mock_subprocess.run.call_args_list
                                if "sealforge-tls.py" in str(c)]
            self.assertEqual(1, len(subprocess_calls))
            timeout = subprocess_calls[0][1].get("timeout", subprocess_calls[0][0][5])
            self.assertEqual(120, timeout)


@unittest.skipUnless(os.environ.get("SEALFORGE_TEST_BACKUP_POSTGRES") == "1",
                     "set SEALFORGE_TEST_BACKUP_POSTGRES=1 to use ephemeral PostgreSQL containers")
class NativePostgresTests(unittest.TestCase):
    def test_postgres_exports_and_imports_data_in_separate_projects(self):
        with tempfile.TemporaryDirectory() as temp, tempfile.TemporaryFile() as dump:
            root = Path(temp)
            stacks = []
            try:
                for name in ("origin", "destination"):
                    directory = root / name
                    directory.mkdir()
                    (directory / ".env").write_text("POSTGRES_USER=fixture\nPOSTGRES_PASSWORD=fixture-db-only\n")
                    (directory / backup.COMPOSE).write_text("""services:
  postgres:
    image: postgres:16-alpine
    environment:
      POSTGRES_USER: ${POSTGRES_USER:?required}
      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD:?required}
      POSTGRES_DB: sealforge
    healthcheck:
      test: [CMD-SHELL, pg_isready -h 127.0.0.1 -U fixture -d sealforge]
      interval: 1s
      timeout: 2s
      retries: 30
""")
                    stack = backup.Stack(directory, "sf-backup-test-" + secrets.token_hex(6), "local", False)
                    stacks.append(stack)
                    stack.compose("up", "-d", "--wait", "--wait-timeout", "40", timeout=60)
                    self.assertEqual(1, len(stack.validate_container_scope()))
                    stack.postgres16()
                source, target = stacks
                source.pg("psql", "-v", "ON_ERROR_STOP=1", "-c",
                          "CREATE TABLE fixture (value text); INSERT INTO fixture VALUES ('restored data');")
                source.pg("pg_dump", "--format=custom", "--no-owner", "--no-acl", stdout=dump)
                dump.seek(0)
                self.assertEqual(b"PGDMP", dump.read(5))
                dump.seek(0)
                dump.flush()
                listing = backup.docker("run", "--rm", "--network", "none", "--pull", "never", "-i",
                                        "postgres:16-alpine", "pg_restore", "--list", stdin=dump, timeout=30)
                self.assertEqual(0, listing.returncode)
                self.assertIn(b"fixture", listing.stdout)
                dump.seek(0)
                self.assertEqual(b"PGDMP", dump.read(5))
                dump.seek(0)
                target.pg("pg_restore", "--single-transaction", "--exit-on-error", "--no-owner", "--no-acl", stdin=dump)
                self.assertEqual(b"restored data", target.pg("psql", "-XAt", "-c", "SELECT * FROM fixture").strip())
            finally:
                for stack in reversed(stacks):
                    stack.compose("down", "--volumes", timeout=45)


class BundleRootsTests(unittest.TestCase):
    def test_bundle_roots_includes_host_tls(self):
        roots = backup.bundle_roots()
        self.assertIn("host/tls", roots)
        self.assertNotIn("host/certs", roots)

    def test_bundle_roots_excludes_nginx_volume(self):
        roots = backup.bundle_roots()
        self.assertNotIn("volumes/nginx-local-certs", roots)


class ApplyPermissionsTests(unittest.TestCase):
    def test_host_tls_files_get_0600(self):
        with tempfile.NamedTemporaryFile() as f:
            member = tarfile.TarInfo()
            member.mode = 0o644
            backup.apply_permissions(f.fileno(), member, "host/tls")
            self.assertEqual(0o600, os.fstat(f.fileno()).st_mode & 0o777)

    def test_host_tls_dir_not_in_apply_permissions(self):
        with tempfile.NamedTemporaryFile() as f:
            member = tarfile.TarInfo()
            member.mode = 0o755
            backup.apply_permissions(f.fileno(), member, "host/tls")
            self.assertEqual(0o600, os.fstat(f.fileno()).st_mode & 0o777)


class ArchiveTLSRetentionTests(unittest.TestCase):
    def test_roundtrip_preserves_host_tls_entries(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            output = directory / "restore"
            output.mkdir()
            data = self.archive(directory)
            data.seek(0)
            roots = {name: output / name.replace("/", "-") for name in backup.bundle_roots()}
            dump = io.BytesIO()
            manifest_out, settings = backup.read_archive(data, roots.__getitem__, dump)
            self.assertIn("host/tls", roots)
            tls_root = roots["host/tls"]
            self.assertTrue(tls_root.exists())
            self.assertEqual(0o700, tls_root.stat().st_mode & 0o777)
            active = tls_root / "active"
            self.assertTrue(active.exists())
            self.assertEqual(0o700, active.stat().st_mode & 0o777)
            self.assertEqual(b"-----BEGIN CERTIFICATE-----\nfixture\n-----END CERTIFICATE-----\n",
                             (active / "fullchain.pem").read_bytes())
            self.assertEqual(0o600, (active / "fullchain.pem").stat().st_mode & 0o777)
            self.assertEqual(b"-----BEGIN PRIVATE KEY-----\nfixture\n-----END PRIVATE KEY-----\n",
                             (active / "key.pem").read_bytes())
            self.assertEqual(0o600, (active / "key.pem").stat().st_mode & 0o777)
            self.assertEqual(b"-----BEGIN CERTIFICATE-----\nca fixture\n-----END CERTIFICATE-----\n",
                             (active / "ca.pem").read_bytes())
            self.assertEqual(0o600, (active / "ca.pem").stat().st_mode & 0o777)

    def test_rejects_unknown_host_tls_children(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            output = directory / "restore"
            output.mkdir()
            tls_dir = directory / "src-host-tls"
            tls_dir.mkdir()
            tls_dir.joinpath("instance.conf").write_bytes(b"dummy")
            member = tarfile.TarInfo("host/tls/instance.conf")
            member.size = 5
            member.type = tarfile.REGTYPE
            data = io.BytesIO()
            backup.write_archive(data, self.manifest, self.env, self.compose, io.BytesIO(self.dump),
                                 [e for e in backup.collect_tree(tls_dir, "host/tls", keep_owner=False)])
            data.seek(0)
            with self.assertRaisesRegex(backup.BackupError, "Unexpected"):
                backup.read_archive(data, roots.__getitem__, io.BytesIO())


class RestoreOrderTLSTests(unittest.TestCase):
    def test_tls_probe_runs_after_nginx_starts(self):
        candidate = Mock(project="candidate")
        target = Path(tempfile.mkdtemp())
        target.joinpath("deploy", "scripts").mkdir(parents=True)
        target.joinpath("deploy", "scripts", "sealforge-tls.py").write_text("#!/usr/bin/env python3\n")
        tls_probe_result = Mock(returncode=0, stderr=Mock())

        with patch.object(backup, "subprocess") as mock_subprocess:
            mock_subprocess.run.return_value = tls_probe_result
            with patch.object(backup, "wait_health"):
                backup.activate(candidate, None, io.BytesIO(), {}, target)
            subprocess_calls = [c for c in mock_subprocess.run.call_args_list
                                if "sealforge-tls.py" in str(c)]
            self.assertEqual(1, len(subprocess_calls))
            call_args = subprocess_calls[0][0]
            self.assertIn("--health", call_args[0])
            timeout = subprocess_calls[0][1].get("timeout", subprocess_calls[0][0][5])
            self.assertEqual(120, timeout)

    def test_tls_probe_failure_blocks_restore(self):
        candidate = Mock(project="candidate")
        target = Path(tempfile.mkdtemp())
        target.joinpath("deploy", "scripts").mkdir(parents=True)
        target.joinpath("deploy", "scripts", "sealforge-tls.py").write_text("#!/usr/bin/env python3\n")
        tls_probe_result = Mock(returncode=1, stderr=Mock())
        tls_probe_result.stderr.decode.return_value = "TLS error"

        with patch.object(backup, "subprocess") as mock_subprocess:
            mock_subprocess.run.return_value = tls_probe_result
            with patch.object(backup, "wait_health"):
                with self.assertRaisesRegex(backup.BackupError, "TLS probe failed"):
                    backup.activate(candidate, None, io.BytesIO(), {}, target)

    def test_tls_prepare_failure_blocks_restore(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            payload = self.archive(directory)

            def volume_path(project, suffix):
                path = directory / f"{project}_{suffix}"
                path.mkdir()
                return path

            target = directory / "destination"
            tls_prepare_result = Mock(returncode=1)
            tls_prepare_result.stderr.decode.return_value = "TLS prepare error"

            with (patch.object(backup, "checked_directory", side_effect=Path),
                  patch.object(backup, "decrypted", return_value=payload),
                  patch.object(backup, "docker_text", return_value=""),
                  patch.object(backup, "docker", return_value=Mock(returncode=0)) as docker,
                  patch.object(backup, "volume_path", side_effect=volume_path),
                  patch.object(backup, "subprocess") as mock_subprocess):
                mock_subprocess.run.return_value = tls_prepare_result
                with self.assertRaisesRegex(backup.BackupError, "TLS prepare failed"):
                    backup.restore("fixture.tar.age", target, ROOT, replace=None)
            self.assertFalse(target.exists())
            self.assertEqual([], list(directory.glob(".sealforge-restore-*")))
            self.assertEqual(len(backup.VOLUMES), docker.call_count)

    def test_tls_prepare_before_rename(self):
        with tempfile.TemporaryDirectory() as temp:
            directory = Path(temp)
            payload = self.archive(directory)

            def volume_path(project, suffix):
                path = directory / f"{project}_{suffix}"
                path.mkdir()
                return path

            target = directory / "destination"
            staging_dir = directory / "staging"
            staging_dir.mkdir()
            staging_dir.joinpath("deploy", "scripts").mkdir(parents=True)
            staging_dir.joinpath("deploy", "scripts", "sealforge-tls.py").write_text("#!/usr/bin/env python3\n")
            tls_prepare_result = Mock(returncode=0)

            rename_called = []
            original_rename = staging_dir.rename

            def capture_rename(dest):
                rename_called.append(dest)
                return original_rename(dest)

            with (patch.object(backup, "checked_directory", side_effect=Path),
                  patch.object(backup, "decrypted", return_value=payload),
                  patch.object(backup, "docker_text", return_value=""),
                  patch.object(backup, "docker", return_value=Mock(returncode=0)) as docker,
                  patch.object(backup, "volume_path", side_effect=volume_path),
                  patch.object(Path, "rename", side_effect=capture_rename),
                  patch.object(backup, "subprocess") as mock_subprocess):
                mock_subprocess.run.return_value = tls_prepare_result
                backup.restore("fixture.tar.age", target, ROOT, replace=None)
            self.assertEqual(1, len(rename_called))
            self.assertTrue(staging_dir.exists())
            prepare_calls = [c for c in mock_subprocess.run.call_args_list
                             if "sealforge-tls.py" in str(c) and "prepare" in str(c)]
            self.assertEqual(1, len(prepare_calls))


if __name__ == "__main__":
    unittest.main()
