"""The supported startup commands must fail closed before enabling any writer."""

import importlib.util
import io
import json
from pathlib import Path
import re
import runpy
import subprocess
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("compose_operations", ROOT / "ops/compose.py")
operations = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(operations)
GATEWAY_SPEC = importlib.util.spec_from_file_location("gateway_runner", ROOT / "scripts/test_gateway.py")
gateway = importlib.util.module_from_spec(GATEWAY_SPEC)
GATEWAY_SPEC.loader.exec_module(gateway)


class RecordingStack(operations.Stack):
    def __init__(self, fail=None, running=False, **environment):
        with patch.object(operations, "development_options", return_value=environment):
            super().__init__(environment=environment)
        self.calls = []
        self.fail = fail
        self.running = running
        self.identity = {"ASPNETCORE_ENVIRONMENT": "Development",
                         "Modules__Identity__Email__PublicOrigin": "http://localhost:3000"}

    def run(self, *arguments, tools=False, quiet=False, capture=False):
        self.calls.append((arguments, tools))
        if arguments == self.fail:
            raise subprocess.CalledProcessError(17, arguments)
        if arguments[0] == "config" and capture:
            document = {"services": {"identity-service": {"environment": self.identity}}}
            return SimpleNamespace(stdout=json.dumps(document).encode())
        if arguments[0] == "ps":
            return SimpleNamespace(stdout=b"web-client\nidentity-service\n" if self.running else b"")


def tool(name, *arguments):
    return ("run", "--rm", "--no-deps", "-T", name, *arguments)


class ComposeOperationsTests(unittest.TestCase):
    def test_development_starts_without_optional_services_or_model_downloads(self):
        stack = RecordingStack()
        self.assertEqual([Path(p).name for p in stack.command if p.endswith(".yaml")],
                         ["compose.yaml", "compose.dev.yaml"])
        with patch.object(stack, "prepare_models") as prepare:
            stack.execute("setup")
            stack.execute("up")
            prepare.assert_not_called()

    def test_moderation_is_opt_in_and_reuses_local_weights(self):
        stack = RecordingStack(SCDC_MODERATION="1")
        self.assertIn(str(ROOT / "ops/compose/compose.moderation.yaml"), stack.command)
        with tempfile.TemporaryDirectory() as folder, patch.object(operations, "ROOT", Path(folder)):
            stack.prepare_models()
            self.assertIn((tool("moderation-prepare"), True), stack.calls)
            models = Path(folder) / ".local/ai/models"
            models.mkdir(parents=True)
            for name in ("image.onnx", "det.onnx", "vi.onnx", "vi.yml", "svm.joblib"):
                (models / name).write_bytes(b"fixture")
            stack.calls.clear()
            stack.prepare_models()
            self.assertEqual(stack.calls, [])
        self.assertFalse(RecordingStack(SCDC_MODERATION="0").moderation)
        self.assertFalse(RecordingStack(SCDC_MESSAGING_ROLLBACK="1", SCDC_MODERATION="1").moderation)

    def test_cloud_profile_checks_before_stopping_and_again_before_restart(self):
        stack = RecordingStack(running=True, SCDC_MEDIA_CLOUD="1")
        stack.execute("up")
        files = [p for p in stack.command if p.endswith('.yaml')]
        self.assertIn(str(ROOT / 'ops/compose/compose.media-cloud.yaml'), files)
        self.assertIn(str(ROOT / 'ops/compose/compose.media-cloud.dev.yaml'), files)
        calls = [args for args, _ in stack.calls]
        self.assertIn(('stop', *operations.WRITERS, 'media-service'), calls)
        self.assertIn(('up', '-d', '--no-build', *operations.INFRASTRUCTURE, 'media-postgres'), calls)
        stop = calls.index(('stop', *operations.WRITERS, 'media-service'))
        self.assertIn(tool('identity-cutover-gate'), calls[:stop])
        self.assertIn(tool('identity-cutover-gate'), calls[stop+1:])

    def test_removed_dev_switch_cannot_silently_select_production(self):
        with self.assertRaisesRegex(ValueError, "SCDC_DEV"):
            RecordingStack(SCDC_DEV="0")

    def test_testing_runs_the_isolated_gateway_without_initializing_development(self):
        with patch.object(operations.os, "environ", {"ENGINE": "docker", "SCDC_DEV": "0"}), \
                patch.object(operations, "Stack") as development, patch.object(operations.subprocess, "run") as run:
            self.assertEqual(operations.main(["test"]), 0)
            run.assert_called_once_with([operations.sys.executable, str(ROOT / "scripts/test_gateway.py"),
                                         "--engine", "docker", "--gateway-grep", "Identity cookie"],
                                        cwd=ROOT, check=True)
            self.assertNotEqual(operations.main(["test", "-p", "scdc"]), 0)
            self.assertEqual(run.call_count, 1)
            development.assert_not_called()

    def test_testing_ignores_dev_project_credentials_and_optional_features(self):
        dev = {"COMPOSE_PROJECT_NAME": "scdc", "COMPOSE_ENV_FILES": ".env", "COMPOSE_ARGS": "-p scdc",
               "SCDC_DEV_TOKENS": "true", "SCDC_MODERATION": "1", "SCDC_MEDIA_CLOUD": "1",
               "SCDC_SAMPLE": "1", "SCDC_WEB_ORIGIN": "http://localhost:3000",
               "SCDC_OBSERVE_ORIGIN": "http://localhost:5080", "COMMUNITY_OPERATION_KEY": "dev-only",
               "IDENTITY_DB_PASSWORD": "dev-only", "SCDC_EMAIL_SENDER": "dev@example.test"}
        with patch.object(gateway.os, "environ", dev):
            for suite, tokens in [("identity", "false"), ("gateway", "true")]:
                env = gateway.gateway_environment("scdc-gateway-123", ROOT, "docker", 15310, [suite])
                self.assertFalse(dev.keys() & env.keys())
                self.assertEqual(env["COMPOSE_DISABLE_ENV_FILE"], "1")
                self.assertTrue(env["SCDC_GATEWAY_DATABASE"].endswith("_test"))
                self.assertEqual(env["GATEWAY_IDENTITY_DEVELOPMENT_TOKENS"], tokens)

    def setUp(self):
        printing = patch("builtins.print")
        printing.start()
        self.addCleanup(printing.stop)

    def test_setup_prepares_and_migrates_before_readiness_and_runtime(self):
        stack = RecordingStack()
        stack.execute("setup")
        calls = [args for args, _ in stack.calls]
        positions = [calls.index(args) for args in [
            ("build",), ("stop", *operations.WRITERS),
            tool("identity-keygen"), tool("messaging-cursor-keygen"),
            tool("community-database-init"), tool("messaging-database-init"),
            tool("messaging-keygen", "--check-bootstrap"), tool("messaging-keygen"),
            tool("identity-cutover-gate"), tool("messaging-cutover-gate"),
            tool("community-cutover-gate"), tool("identity-email-migration"),
            tool("identity-account-migration"),
            tool("community-admission-migration"),
            tool("identity-email-migration", "--check"),
            tool("identity-account-migration", "--check"),
            tool("community-admission-migration", "--check"),
            tool("chat-service", "--encrypt-message-storage"),
            ("up", "-d", "--no-build", "--remove-orphans"),
        ]]
        self.assertEqual(positions, sorted(positions))
        self.assertTrue(all(tools for args, tools in stack.calls if args[0] == "run" and "--entrypoint" not in args))

    def test_isolated_media_setup_with_prebuilt_hosts_runs_all_runtime_upgrades(self):
        stack = RecordingStack(SCDC_MEDIA_CLOUD="1", SCDC_MODERATION="0")
        stack.execute("setup", skip_build=True)
        calls = [args for args, _ in stack.calls]
        self.assertFalse(any(args[0] == "build" for args in calls))
        self.assertIn(tool("community-admission-migration"), calls)
        self.assertIn(tool("community-admission-migration", "--check"), calls)
        self.assertIn(tool("chat-service", "--encrypt-message-storage"), calls)
        self.assertEqual(calls[-1], ("up", "-d", "--no-build", "--remove-orphans"))

    def test_up_checks_existing_database_without_preparing_or_migrating(self):
        stack = RecordingStack()
        stack.execute("up")
        calls = [args for args, _ in stack.calls]
        self.assertIn(tool("identity-email-migration", "--check"), calls)
        self.assertNotIn(tool("identity-email-migration"), calls)
        self.assertIn(tool("identity-account-migration", "--check"), calls)
        self.assertNotIn(tool("identity-account-migration"), calls)
        self.assertNotIn(tool("community-database-init"), calls)
        self.assertNotIn(tool("identity-keygen"), calls)
        self.assertLess(calls.index(("stop", *operations.WRITERS)), calls.index(tool("identity-cutover-gate")))
        self.assertEqual(calls[-1], ("up", "-d", "--no-build", "--remove-orphans"))

    def test_running_stack_survives_early_check_failure(self):
        for failure in [tool("messaging-cutover-gate"), tool("identity-cutover-gate"), tool("community-cutover-gate"),
                        tool("identity-email-migration", "--check"), tool("identity-account-migration", "--check"),
                        tool("community-admission-migration", "--check"), tool("messaging-keygen", "--check")]:
            with self.subTest(failure=failure):
                stack = RecordingStack(fail=failure, running=True)
                with self.assertRaises(subprocess.CalledProcessError):
                    stack.execute("up")
                calls = [args for args, _ in stack.calls]
                self.assertFalse(any(args[0] in ("stop", "up") for args in calls))
                self.assertNotIn(tool("moderation-prepare"), calls)

    def test_compatible_pending_migration_is_allowed_but_drift_prevents_shutdown(self):
        for action in ("setup", "migrate"):
            for name in ("identity-email-migration", "identity-account-migration", "community-admission-migration"):
                with self.subTest(action=action, migration=name):
                    stack = RecordingStack(fail=tool(name, "--check-upgrade"), running=True)
                    with self.assertRaises(subprocess.CalledProcessError):
                        stack.execute(action)
                    self.assertFalse(any(args[0] in ("stop", "up") for args, _ in stack.calls))
        stack = RecordingStack(running=True)
        stack.execute("migrate")
        calls = [args for args, _ in stack.calls]
        stop = calls.index(("stop", *operations.WRITERS))
        self.assertIn(tool("identity-email-migration", "--check-upgrade"), calls[:stop])
        self.assertIn(tool("identity-email-migration", "--check"), calls[stop + 1:])

    def test_missing_content_key_cannot_be_replaced_over_encrypted_storage(self):
        stack = RecordingStack(running=True)
        with patch.object(stack, "tool", side_effect=[subprocess.CalledProcessError(42, "missing key"),
                                                     subprocess.CalledProcessError(1, "encrypted")]) as check:
            with self.assertRaises(subprocess.CalledProcessError):
                stack.check_messaging_keys("--check-upgrade")
            self.assertEqual(check.call_args.args, ("messaging-cutover-gate", "--require-plaintext"))

    def test_config_is_read_only_and_checks_effective_identity_settings(self):
        stack = RecordingStack()
        stack.execute("config")
        self.assertEqual([args[0] for args, _ in stack.calls], ["config", "config"])
        for mode in ("Staging", "Production"):
            with self.subTest(mode=mode):
                stack = RecordingStack(running=True)
                stack.identity["DOTNET_ENVIRONMENT"] = mode
                with self.assertRaisesRegex(ValueError, "HTTPS"):
                    stack.execute("up")
                stack.identity["Modules__Identity__Email__PublicOrigin"] = "https://app.example.test"
                with self.assertRaisesRegex(ValueError, "certificate"):
                    stack.execute("up")
                self.assertFalse(any(args[0] != "config" for args, _ in stack.calls))
                stack.identity["Modules__Identity__Email__KeyCertificatePath"] = "/run/secrets/cert"
                stack.execute("config")

    def test_config_does_not_log_credentials_or_create_secrets(self):
        stack = operations.Stack(environment={"SCDC_ENV_FILE": "sentinel-secret.env"})
        with patch.object(operations.subprocess, "run", side_effect=subprocess.CalledProcessError(
                1, "config", stderr=b"sentinel-secret")) as run, patch("sys.stderr", new_callable=io.StringIO) as err:
            with self.assertRaises(RuntimeError) as caught:
                stack.execute("config")
            self.assertNotIn("sentinel-secret", str(caught.exception) + err.getvalue())
            self.assertEqual(run.call_args.kwargs["stderr"], subprocess.DEVNULL)
            self.assertEqual(run.call_args.kwargs["stdout"], subprocess.PIPE)

    def test_check_origins_reject_credentials_before_logging_or_starting_services(self):
        stack = RecordingStack(SCDC_WEB_ORIGIN="http://test:sentinel@localhost:3000")
        for action in ("config", "up", "check"):
            with self.assertRaisesRegex(ValueError, "SCDC_WEB_ORIGIN") as caught:
                stack.execute(action)
            self.assertNotIn("sentinel", str(caught.exception))
        self.assertEqual(stack.calls, [])

    def test_invalid_origin_port_fails_before_shutdown_without_echoing_input(self):
        for port in ("invalid-port", "65536"):
            stack = RecordingStack(running=True)
            stack.identity["Modules__Identity__Email__PublicOrigin"] = "http://localhost:" + port
            with self.assertRaisesRegex(ValueError, "PublicOrigin") as caught:
                stack.execute("up")
            self.assertNotIn(port, str(caught.exception))
            self.assertFalse(any(args[0] != "config" for args, _ in stack.calls))

    def test_failed_identity_file_check_keeps_all_writers_serving(self):
        stack = RecordingStack(running=True)
        stack.execute("preflight")
        check = next(args for args, _ in stack.calls if "--entrypoint" in args and "identity-service" in args)
        self.assertIn("Modules__Identity__Email__KeyCertificatePath", check[-1])
        stack = RecordingStack(fail=check, running=True)
        with self.assertRaises(subprocess.CalledProcessError):
            stack.execute("up")
        self.assertFalse(any(args[0] in ("stop", "up") for args, _ in stack.calls))

    def test_make_delegates_every_stack_action_to_the_same_cli(self):
        make = (ROOT / "Makefile").read_text(encoding="utf-8")
        actions = next(line for line in make.splitlines() if line.startswith("ACTIONS :="))
        self.assertCountEqual(actions.split()[2:], operations.DEVELOPMENT + operations.STANDALONE)
        self.assertIn("$(ACTIONS):\n\t$(STACK) $@", make)

    def test_cli_owns_setup_and_read_only_actions_do_not_bootstrap(self):
        for action, steps in {"setup": ["init", "setup", "check"], "up": ["init", "up"],
                              "build": ["init", "build"], "migrate": ["init", "migrate"],
                              "config": ["config"], "preflight": ["preflight"], "down": ["down"]}.items():
            with self.subTest(action=action), patch.object(operations, "Stack") as factory:
                stack = factory.return_value
                stack.rollback = stack.messaging_rollback = False
                self.assertEqual(operations.main([action]), 0)
                self.assertEqual([c.args[0] for c in stack.execute.call_args_list], steps)

    def test_setup_failure_does_not_call_check(self):
        stack = RecordingStack()
        with patch.object(operations, "Stack", return_value=stack), patch.object(
                stack, "execute", side_effect=[None, subprocess.CalledProcessError(23, "setup")]) as execute:
            self.assertEqual(operations.main(["setup"]), 23)
            self.assertEqual(execute.call_count, 2)

    def test_health_retries_empty_reply_and_only_accepts_http_200(self):
        responses = [SimpleNamespace(returncode=52, stdout=b"000"),
                     SimpleNamespace(returncode=0, stdout=b"503"),
                     SimpleNamespace(returncode=0, stdout=b"200")]
        with patch.object(operations.subprocess, "run", side_effect=responses), patch.object(operations.time, "sleep") as sleep:
            operations.check_http("http://localhost:3000/")
            self.assertEqual(sleep.call_count, 2)
        with patch.object(operations.time, "monotonic", side_effect=[0, 46]), \
                patch.object(operations.subprocess, "run", return_value=responses[1]):
            with self.assertRaisesRegex(RuntimeError, "HTTP 503"):
                operations.check_http("http://localhost:3000/")

    def test_doctor_checks_template_on_new_machine_without_creating_files(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "missing.env"
            with patch.object(operations.os, "environ", {"SCDC_ENV_FILE": str(path), "ENGINE": "docker"}), \
                    patch.object(operations.shutil, "which", return_value="/tool"), \
                    patch.object(operations.subprocess, "run", return_value=SimpleNamespace(returncode=0)), \
                    patch.object(operations, "Stack") as stack:
                self.assertEqual(operations.main(["doctor"]), 0)
                self.assertEqual(stack.call_args.kwargs["environment"]["SCDC_ENV_FILE"], ".env.example")
                stack.return_value.validate.assert_called_once_with()
                stack.return_value.execute.assert_not_called()
                self.assertFalse(path.exists())

    def test_build_filters_to_enabled_buildable_services(self):
        stack = RecordingStack(SERVICE="chat-service")
        config = {"services": {"chat-service": {"build": {}}, "postgres": {"image": "postgres"}}}
        with patch.object(stack, "resolved_config", return_value=config):
            stack.execute("build")
            for bad in ("--push", "postgres", "media-service"):
                stack.environment["SERVICE"] = bad
                with self.assertRaisesRegex(ValueError, "SERVICE"):
                    stack.execute("build")
        self.assertEqual(stack.calls, [(("build", "chat-service"), False)])

    def test_service_argument_is_not_passed_as_a_compose_option(self):
        stack = RecordingStack(SERVICE="postgres")
        with patch.object(operations, "Stack", return_value=stack) as factory, \
                patch.object(stack, "resolved_config", return_value={"services": {"chat-service": {}}}):
            self.assertEqual(operations.main(["logs", "chat-service", "-p", "demo"]), 0)
            factory.assert_called_once_with(["-p", "demo"])
            self.assertEqual(stack.calls, [(("logs", "--tail=100", "chat-service"), False)])

    def test_backend_migration_list_tracks_ci_in_order(self):
        ci = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        runner = (ROOT / "tests/containers/run-backend.sh").read_text(encoding="utf-8")
        migrations = re.findall(r"SCDC\.DbMigrator\.dll database/postgres/(\S+\.sql)", ci)
        self.assertTrue(migrations)
        self.assertEqual(re.findall(r"^\s+((?:identity|community)/\S+\.sql)", runner, re.M), migrations)

    def test_moderation_limits_without_loading_models(self):
        path = ROOT / "services/Moderation/config.py"
        with patch.object(operations.os, "environ", {}):
            defaults = runpy.run_path(str(path))
            self.assertEqual((defaults["MAX_CONCURRENT_CHECKS"], defaults["QUEUE_TIMEOUT_SECONDS"]), (1, 2))
            operations.os.environ["SCDC_AI_QUEUE_TIMEOUT_SECONDS"] = "5"
            self.assertEqual(runpy.run_path(str(path))["QUEUE_TIMEOUT_SECONDS"], 5)
            operations.os.environ["SCDC_AI_MAX_CONCURRENT_CHECKS"] = "0"
            with self.assertRaisesRegex(ValueError, "SCDC_AI_MAX_CONCURRENT_CHECKS"):
                runpy.run_path(str(path))

    def test_preview_never_uses_the_dev_project_or_deletes_volumes(self):
        dev = {"ENGINE": "docker", "COMPOSE_PROJECT_NAME": "scdc", "COMPOSE_ARGS": "-p scdc",
               "COMPOSE_ENV_FILES": "private", "SCDC_ENV_FILE": ".env",
               "SCDC_COMMUNITY_PREVIEW_SECRET_DIR": str(ROOT / "preview-test")}
        with patch.object(operations.os, "environ", dev), patch.object(operations.subprocess, "run") as run, \
                patch.object(operations, "check_http") as check:
            for action in ("preview-up", "preview-down"):
                self.assertEqual(operations.main([action]), 0)
                cmd = run.call_args.args[0]
                self.assertEqual(cmd[:4], ["docker", "compose", "-p", "scdc-community-preview"])
                self.assertNotIn("--volumes", cmd)
                self.assertEqual(run.call_args.kwargs["env"]["COMPOSE_DISABLE_ENV_FILE"], "1")
                self.assertNotIn("COMPOSE_PROJECT_NAME", run.call_args.kwargs["env"])
            self.assertEqual([c.args[0] for c in check.call_args_list],
                             ["http://127.0.0.1:5082/health/live", "http://127.0.0.1:5082/health/database"])

    def test_failed_backend_suite_cleans_up_only_its_own_project(self):
        with patch.object(operations.os, "environ", {"COMPOSE_PROJECT_NAME": "scdc"}), \
                patch.object(operations.subprocess, "run",
                             side_effect=[subprocess.CalledProcessError(7, "run"), None]) as run:
            self.assertEqual(operations.main(["test-backend"]), 7)
            start, stop = [call.args[0] for call in run.call_args_list]
            self.assertRegex(start[3], "^scdc-backend-[a-f0-9]+$")
            self.assertEqual(start[:6], stop[:6])
            self.assertEqual(stop[6:], ["down", "--volumes", "--remove-orphans"])
            self.assertNotIn("COMPOSE_PROJECT_NAME", run.call_args.kwargs["env"])

    def test_missing_runtime_secret_is_rejected_before_stopping_services(self):
        stack = RecordingStack(running=True)
        config = stack.resolved_config()
        with tempfile.TemporaryDirectory() as folder:
            missing = Path(folder) / "missing"
            config["secrets"] = {"identity_database_password": {"file": str(missing)}}
            with patch.object(stack, "resolved_config", return_value=config):
                with self.assertRaisesRegex(RuntimeError, "identity_database_password"):
                    stack.execute("up")
            self.assertFalse(missing.exists())
            self.assertFalse(any(args[0] in ("up", "stop") for args, _ in stack.calls))

    def test_failed_migration_never_starts_writers(self):
        stack = RecordingStack(fail=tool("identity-email-migration"), running=True)
        with self.assertRaises(subprocess.CalledProcessError):
            stack.execute("setup")
        self.assertIn((("stop", *operations.WRITERS), False), stack.calls)
        self.assertNotIn((("up", "-d", "--no-build", "--remove-orphans"), False), stack.calls)

    def test_migrate_finishes_with_writers_stopped(self):
        stack = RecordingStack()
        stack.execute("migrate")
        self.assertIn((("stop", *operations.WRITERS), False), stack.calls)
        self.assertIn((tool("identity-email-migration"), True), stack.calls)
        self.assertLess(stack.calls.index((tool("messaging-keygen"), True)),
                        stack.calls.index((tool("chat-service", "--encrypt-message-storage"), True)))
        self.assertNotIn((("up", "-d", "--no-build", "--remove-orphans"), False), stack.calls)

    def test_standalone_preflight_is_read_only_and_does_not_stop_apps(self):
        stack = RecordingStack()
        stack.execute("preflight")
        self.assertFalse(any(args[0] in ("stop", "build", "up") for args, _ in stack.calls))
        self.assertEqual([args for args, tools in stack.calls if tools and args[0] == "run"], [
            tool("identity-cutover-gate"), tool("messaging-cutover-gate"), tool("community-cutover-gate"),
            tool("identity-email-migration", "--check"),
            tool("identity-account-migration", "--check"),
            tool("community-admission-migration", "--check"), tool("messaging-keygen", "--check"),
        ])

    def test_rollback_uses_rollback_gate_and_never_prepares_or_migrates(self):
        stack = RecordingStack(SCDC_ROLLBACK="1")
        stack.execute("up")
        self.assertIn((tool("community-cutover-gate", "--rollback"), True), stack.calls)
        self.assertNotIn((tool("community-cutover-gate"), True), stack.calls)
        self.assertNotIn((tool("community-database-init"), True), stack.calls)
        self.assertFalse(any("community-admission-migration" in args for args, _ in stack.calls))
        self.assertTrue(stack.overrides[-1].endswith("compose.community-rollback.yaml"))
        for action in ("setup", "migrate"):
            stack = RecordingStack(SCDC_ROLLBACK="1")
            with self.assertRaises(ValueError):
                stack.execute(action)
            self.assertEqual(stack.calls, [])

    def test_up_reuses_built_images_with_development_settings(self):
        stack = RecordingStack()
        stack.execute("up")
        self.assertIn(str(ROOT / "compose.dev.yaml"), stack.command)
        self.assertNotIn((("build",), False), stack.calls)
        self.assertIn((("up", "-d", "--no-build", "--remove-orphans"), False), stack.calls)

    def test_tool_and_runtime_commands_keep_project_env_file_and_override_order(self):
        config_path = ROOT / "config with spaces.env"
        stack = operations.Stack(["-p", "isolated-test"], environment={
            "COMPOSE": "podman compose", "SCDC_ENV_FILE": str(config_path),
            "COMPOSE_ARGS": "-f '/tmp/overlay with spaces.yaml'", "SCDC_SAMPLE": "1",
        })
        with patch.object(operations.subprocess, "run") as run:
            stack.tool("identity-cutover-gate")
            command = run.call_args.args[0]
            self.assertEqual(command[:2], ["podman", "compose"])
            self.assertIn(str(config_path), command)
            self.assertIn("/tmp/overlay with spaces.yaml", command)
            self.assertLess(command.index(str(ROOT / "ops/compose/compose.prepare.yaml")),
                            command.index("/tmp/overlay with spaces.yaml"))
            self.assertIn("isolated-test", command)
            self.assertIn(str(ROOT / "ops/compose/compose.sample.yaml"), command)

    def test_down_never_deletes_volumes(self):
        stack = RecordingStack()
        stack.execute("down")
        self.assertEqual(stack.calls, [(("down", "--remove-orphans"), False)])

    def test_main_returns_nonzero_for_a_failed_operation(self):
        with patch.object(operations, "development_options", return_value={}), \
                patch.object(operations.Stack, "execute", side_effect=subprocess.CalledProcessError(17, "gate")):
            self.assertEqual(operations.main(["up"]), 17)

    def test_messaging_rollback_checks_its_own_data_gate_without_migrating(self):
        stack = RecordingStack(SCDC_MESSAGING_ROLLBACK="1")
        stack.execute("up")
        self.assertIn((tool("messaging-cutover-gate", "--rollback"), True), stack.calls)
        self.assertNotIn((tool("messaging-cutover-gate"), True), stack.calls)
        self.assertIn((tool("community-cutover-gate"), True), stack.calls)
        for action in ("setup", "migrate"):
            stack = RecordingStack(SCDC_MESSAGING_ROLLBACK="1")
            with self.assertRaises(ValueError): stack.execute(action)
            self.assertEqual(stack.calls, [])


if __name__ == "__main__":
    unittest.main()
