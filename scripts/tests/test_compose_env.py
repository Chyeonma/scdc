"""Resolve owner-local environment files and deployment modes with Compose itself."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

from ops.compose import Stack

ROOT = Path(__file__).resolve().parents[2]
COMPOSE = ["docker", "compose"] if shutil.which("docker") else ["docker-compose"]


@unittest.skipUnless(shutil.which(COMPOSE[0]), "Docker Compose CLI is required to resolve configuration")
class ServiceEnvironmentTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.env_file = self.directory / "stack.env"
        self.env_file.write_text("")
        self.environment = {
            key: os.environ[key]
            for key in ("PATH", "HOME", "LANG", "SystemRoot", "USERPROFILE", "ProgramFiles")
            if key in os.environ
        }
        self.environment.update(
            COMMUNITY_OPERATION_KEY="Y29tcG9zZS10ZXN0LW9ubHkta2V5LWF0LWxlYXN0LTMyLWJ5dGVz",
            SCDC_COMMUNITY_ROLLBACK_IMAGE="example.invalid/verified-legacy:test",
            SCDC_EMAIL_SENDER="compose-check@example.invalid",
        )

    def resolve(self, *overlays, tools=False):
        command = [*COMPOSE, "--project-directory", str(ROOT), "--env-file", str(self.env_file),
                   "-f", str(ROOT / "compose.yaml")]
        for path in overlays:
            command += ["-f", str(ROOT / path)]
        if tools:
            command += ["--profile", "tools"]
        result = subprocess.run(command + ["config", "--format", "json"], env=self.environment,
                                text=True, capture_output=True, check=True)
        return json.loads(result.stdout)["services"]

    def stack(self, **overrides):
        env = dict(self.environment, COMPOSE=" ".join(COMPOSE), SCDC_ENV_FILE=str(self.env_file))
        return Stack(environment={**env, **overrides})

    def test_template_selects_only_development_defaults(self):
        self.env_file.write_bytes((ROOT / ".env.example").read_bytes())
        stack = self.stack()
        config = stack.resolved_config()
        self.assertEqual(config["name"], "scdc")
        self.assertEqual(len(config["services"]), 9)
        self.assertFalse(stack.sample or stack.media or stack.moderation)
        identity = config["services"]["identity-service"]["environment"]
        self.assertEqual(identity["Modules__Identity__ExposeDevelopmentTokens"], "false")
        self.assertNotIn("COMMUNITY_OPERATION_KEY", self.env_file.read_text())

    def test_options_use_compose_interpolation_and_shell_can_turn_them_off(self):
        self.env_file = self.directory / "demo options.env"
        self.env_file.write_text(
            'COMPOSE_PROJECT_NAME=scdc-demo\nSCDC_SAMPLE="1" # demo\nSCDC_MODERATION=1\n'
            "SCDC_MEDIA_CLOUD=${SCDC_MODERATION}\nSCDC_DEV_TOKENS=true\n"
            "SCDC_WEB_ORIGIN=http://localhost:3001\nSCDC_OBSERVE_ORIGIN=http://localhost:5081\n"
            "COMPOSE_ARGS=-f missing.yaml\nSCDC_ROLLBACK=1\nSCDC_MESSAGING_ROLLBACK=1\n")
        before = self.env_file.read_bytes()
        stack = self.stack()
        self.assertEqual(stack.overrides, [])
        self.assertEqual(stack.options["SCDC_WEB_ORIGIN"], "http://localhost:3001")
        self.assertEqual(stack.options["SCDC_OBSERVE_ORIGIN"], "http://localhost:5081")
        config = stack.resolved_config()
        self.assertEqual(config["name"], "scdc-demo")
        self.assertTrue({"sample-service", "moderation", "media-service"} <= config["services"].keys())
        token = "Modules__Identity__ExposeDevelopmentTokens"
        self.assertEqual(config["services"]["identity-service"]["environment"][token], "true")
        stack = self.stack(SCDC_MEDIA_CLOUD="0", SCDC_SAMPLE="0", SCDC_MODERATION="0",
                           SCDC_DEV_TOKENS="false", SCDC_WEB_ORIGIN="http://localhost:3999")
        services = stack.resolved_config()["services"]
        self.assertEqual(len(services), 9)
        self.assertEqual(services["identity-service"]["environment"][token], "false")
        self.assertEqual(stack.options["SCDC_WEB_ORIGIN"], "http://localhost:3999")
        self.assertEqual(self.env_file.read_bytes(), before)

    def test_invalid_feature_is_rejected_without_echoing_the_file(self):
        self.env_file.write_text("SCDC_SAMPLE=invalid-sentinel\n")
        with self.assertRaisesRegex(ValueError, "SCDC_SAMPLE") as error:
            self.stack()
        self.assertNotIn("sentinel", str(error.exception))

    def test_inspection_never_bootstraps_a_missing_file(self):
        self.env_file = self.directory / "uninitialized.env"
        for action in ("config", "preflight"):
            with self.assertRaisesRegex(RuntimeError, "Run init"):
                self.stack().execute(action)
            self.assertFalse(self.env_file.exists())

    def test_messaging_rollback_overrides_runtime_password_file_and_image(self):
        self.environment.update(SCDC_MESSAGING_ROLLBACK_IMAGE="example.invalid/messaging:test",
                                SCDC_MESSAGING_SOURCE_DATABASE="legacy", MESSAGING_DB_PASSWORD="test #$ value")
        chat = self.resolve("compose.dev.yaml", "ops/compose/compose.messaging-rollback.yaml")["chat-service"]
        self.assertEqual(chat["image"], self.environment["SCDC_MESSAGING_ROLLBACK_IMAGE"])
        self.assertNotIn("build", chat)
        self.assertEqual(chat["environment"]["ConnectionStrings__MessagingPasswordFile"], "")
        connection = chat["environment"]["ConnectionStrings__Messaging"].replace("$$", "$")
        self.assertIn("Database=legacy;Username=scdc_messaging;Password=test #$ value", connection)

    def test_only_database_owner_receives_each_runtime_password(self):
        expected = {"identity-service": "identity_database_password",
                    "community-service": "community_database_password",
                    "chat-service": "messaging_database_password",
                    "media-service": "media_database_password"}
        for layers in [(), ("compose.dev.yaml", "ops/compose/compose.media-cloud.yaml",
                            "ops/compose/compose.moderation.yaml")]:
            services = self.resolve(*layers)
            for service, password in expected.items():
                if service == "media-service" and not layers:
                    continue
                mounts = {s["source"] for s in services[service]["secrets"] if "_database_" in s["source"]}
                self.assertEqual(mounts, {password}, service)

    def test_shared_files_only_grant_settings_required_by_each_consumer(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.sample.yaml",
                                "ops/compose/compose.media-cloud.yaml", "ops/compose/compose.prepare.yaml", tools=True)
        names = ("identity-service", "community-service", "chat-service", "media-service", "sample-service", "identity-keygen")
        for name in names:
            env = services[name]["environment"]
            self.assertEqual(env["Authentication__Jwt__Issuer"], "SCDC", name)
            self.assertEqual(env["Authentication__Jwt__Audience"], "SCDC.WebClient", name)
            self.assertEqual("Authentication__Sessions__WriterPasswordFile" in env, name == "identity-service", name)
            self.assertEqual("Modules__Identity__PrivateKeyPath" in env, name in ("identity-service", "identity-keygen"), name)
            self.assertEqual("Telemetry__Enabled" in env, name not in ("media-service", "identity-keygen"), name)
            if name in ("sample-service", "identity-keygen"):
                self.assertNotIn("Authentication__Sessions__Endpoint", env)
            else:
                self.assertEqual(env["Authentication__Sessions__Endpoint"], "auth-redis:6379")

    def test_redis_mount_and_postgres_tools_retain_development_settings(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.prepare.yaml", tools=True)
        redis = services["auth-redis"]
        mount = next(v for v in redis["volumes"] if v["target"].endswith("/redis.conf"))
        self.assertTrue(mount["read_only"])
        self.assertEqual(redis["command"], ["redis-server", mount["target"]])
        settings = dict(line.split() for line in (ROOT / "ops/redis/redis.conf").read_text().splitlines()
                        if line and not line.startswith("#"))
        self.assertEqual(settings, {"appendonly": "yes", "appendfsync": "always", "maxmemory": "128mb",
                                    "maxmemory-policy": "noeviction", "aclfile": "/run/secrets/redis_acl"})
        for owner in ("community", "messaging"):
            self.assertEqual(services[owner + "-database-init"]["environment"],
                             services[owner + "-cutover-gate"]["environment"])
        for tool in ("identity-email-migration", "identity-account-migration"):
            self.assertEqual(services[tool]["environment"]["PGDATABASE"], "scdc_identity")

    def test_preview_and_backend_do_not_share_development_resources(self):
        env = dict(self.environment, COMPOSE_PROJECT_NAME="scdc", SCDC_COMMUNITY_PREVIEW_SECRET_DIR=str(self.directory))
        for project, file, options, count in [
            ("scdc-community-preview", "ops/compose/compose.community-preview.yaml", ["--profile", "community-preview"], 2),
            ("scdc-backend-test", "tests/compose/compose.backend-test.yaml", [], 3)
        ]:
            command = [*COMPOSE, "--env-file", str(self.env_file), "-p", project, "-f", str(ROOT / file),
                       *options, "config", "--format", "json"]
            config = json.loads(subprocess.run(command, env=env, capture_output=True, check=True).stdout)
            self.assertEqual(config["name"], project)
            self.assertEqual(config["networks"]["default"]["name"], project + "_default")
            self.assertEqual(len(config["services"]), count)
            if project == "scdc-community-preview":
                db = config["services"]["community-preview-postgres"]
                self.assertEqual(db["environment"]["POSTGRES_USER"], "scdc_community_preview_admin")
                self.assertIn("-h 127.0.0.1", db["healthcheck"]["test"][-1])
                mounts = {m["target"] for m in db["volumes"]}
                self.assertIn("/opt/scdc/community", mounts)
                self.assertNotIn("/docker-entrypoint-initdb.d/004-admission.sh", mounts)
                self.assertIn("sh /opt/scdc/community/migrate-admission.sh",
                              (ROOT / "database/postgres/community/init.sh").read_text())
            else:
                self.assertFalse(any(s.get("ports") for s in config["services"].values()))
                for key, value in config["services"]["backend"]["environment"].items():
                    if key.startswith("ConnectionStrings__") or key == "SCDC_MEDIA_TEST_DB":
                        self.assertIn("Database=scdc_backend_test;", value)

    def test_dev_tokens_are_explicit_and_smtp_disables_them(self):
        def tokens(*layers):
            return self.resolve(*layers)["identity-service"]["environment"]["Modules__Identity__ExposeDevelopmentTokens"]
        self.assertEqual(tokens("compose.dev.yaml"), "false")
        self.environment["SCDC_DEV_TOKENS"] = "true"
        self.assertEqual(tokens("compose.dev.yaml"), "true")
        self.assertEqual(tokens(), "false")
        self.assertEqual(tokens("compose.dev.yaml", "ops/compose/compose.email.yaml"), "false")

    def test_gateway_waits_for_identity_access_readiness(self):
        services = self.resolve("compose.dev.yaml")
        self.assertEqual(services["web-client"]["depends_on"]["identity-service"]["condition"], "service_healthy")
        self.assertIn("/api/v1/health/identity/access", services["identity-service"]["healthcheck"]["test"][-1])
        self.assertFalse(services["chat-service"].get("ports"))

    def test_moderation_and_media_can_each_run_without_the_other(self):
        base = self.resolve("compose.dev.yaml")
        self.assertNotIn("moderation", base)
        self.assertNotIn("media-service", base)
        self.assertNotIn("Moderation__Url", base["chat-service"]["environment"])
        self.assertEqual(base["identity-service"]["environment"]["Modules__Identity__Email__Enabled"], "false")
        for api in ("identity-service", "community-service", "chat-service"):
            self.assertEqual(base[api]["environment"]["ASPNETCORE_ENVIRONMENT"], "Development")

        ai = self.resolve("compose.dev.yaml", "ops/compose/compose.moderation.yaml")
        self.assertEqual(set(ai) - set(base), {"moderation"})
        self.assertEqual(ai["chat-service"]["environment"]["Moderation__Url"], "http://moderation:8091/")

        media = self.resolve("compose.dev.yaml", "ops/compose/compose.media-cloud.yaml",
                             "ops/compose/compose.media-cloud.dev.yaml")
        self.assertEqual(set(media) - set(base), {"media-service", "media-postgres"})
        self.assertEqual(media["media-service"]["environment"]["ASPNETCORE_ENVIRONMENT"], "Development")
        self.assertNotIn("Moderation__Url", media["chat-service"]["environment"])
        self.assertIn("media-service", media["web-client"]["depends_on"])
        self.assertEqual(media["web-client"]["build"]["args"]["VITE_MEDIA_ENABLED"], "true")

    def test_local_moderation_and_cloud_share_the_gateway_without_extra_host_ports(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.media-cloud.yaml",
                                "ops/compose/compose.media-cloud.dev.yaml", "ops/compose/compose.moderation.yaml",
                                "ops/compose/compose.moderation.local.yaml", "ops/compose/compose.moderation.media-local.yaml")
        web = services["web-client"]
        self.assertEqual(web["build"]["args"]["VITE_MEDIA_ENABLED"], "true")
        self.assertEqual(web["environment"]["SCDC_MEDIA_CONNECT_SOURCES"], "https://*.livekit.cloud wss://*.livekit.cloud")
        self.assertEqual([str(port["published"]) for port in web["ports"]], ["3001"])
        self.assertIn("media-service", web["depends_on"])
        self.assertFalse(services["media-service"].get("ports"))
        self.assertFalse(services["moderation"].get("ports"))
        chat = services["chat-service"]
        self.assertEqual(chat["environment"]["Moderation__Url"], "http://moderation:8091/")
        self.assertEqual(chat["depends_on"]["moderation"]["condition"], "service_healthy")
        self.assertIn("default", chat["networks"])
        self.assertIn("moderation-internal", chat["networks"])

    def test_owner_defaults_keep_authentication_database_and_key_generation_consistent(self):
        services = self.resolve("ops/compose/compose.prepare.yaml", tools=True)
        identity = services["identity-service"]["environment"]
        keys = services["identity-keygen"]["environment"]
        for key in ("Authentication__Jwt__Issuer", "Authentication__Jwt__Audience",
                    "Authentication__Jwt__PublicKeyDirectory", "Authentication__Jwt__KeyIds__0",
                    "Modules__Identity__PrivateKeyPath", "Modules__Identity__SigningKeyId"):
            self.assertEqual(identity[key], keys[key], key)
        for service in ("community-service", "chat-service"):
            environment = services[service]["environment"]
            self.assertEqual(environment["Authentication__Jwt__Issuer"], identity["Authentication__Jwt__Issuer"])
            self.assertEqual(environment["Authentication__Sessions__ReaderPasswordFile"], "/run/secrets/redis_reader_password")
        self.assertEqual(services["community-database-init"]["environment"],
                         services["community-cutover-gate"]["environment"])
        email_rings = {name: mount["source"] for name, service in services.items()
                       for mount in service.get("volumes", []) if mount.get("target") == "/app/email-keys"}
        self.assertEqual(email_rings, {"identity-service": "scdc-identity-email-keys"})

    def test_operator_permissions_are_opt_in_and_only_reach_identity(self):
        base = self.resolve()
        self.assertNotIn("Modules__Identity__Operator__Enabled", base["identity-service"]["environment"])
        policy = self.directory / "operator rights.env"
        policy.write_text("InternalRpc__AllowedPeers__2=identity-operator-test\n"
                          "Modules__Identity__Operator__Enabled=true\n"
                          "Modules__Identity__Operator__Environment=isolated-demo\n")
        self.environment["SCDC_IDENTITY_OPERATOR_ENV_FILE"] = str(policy)
        enabled = self.resolve("ops/compose/compose.identity-operator.yaml")
        self.assertEqual(set(base), set(enabled))
        identity = enabled["identity-service"]["environment"]
        self.assertEqual(identity["Modules__Identity__Operator__Enabled"], "true")
        self.assertEqual(identity["InternalRpc__AllowedPeers__2"], "identity-operator-test")
        for name, service in enabled.items():
            if name != "identity-service":
                self.assertFalse(any(key.startswith("Modules__Identity__Operator__") for key in service.get("environment", {})))

    def test_dev_sample_email_and_rollback_layers_keep_their_overrides(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.sample.yaml",
                                "ops/compose/compose.email.yaml", "ops/compose/compose.community-rollback.yaml")
        identity = services["identity-service"]["environment"]
        self.assertEqual(services["sample-service"]["environment"]["ASPNETCORE_ENVIRONMENT"], "Development")
        self.assertEqual(identity["ASPNETCORE_ENVIRONMENT"], "Development")
        self.assertEqual(identity["Modules__Identity__Email__Enabled"], "true")
        self.assertEqual(identity["Modules__Identity__ExposeDevelopmentTokens"], "false")
        self.assertEqual(identity["InternalRpc__PeerOwners__chat-service__0"], "Messaging")
        self.assertEqual(services["chat-service"]["environment"]["Hosting__CommunityEnabled"], "false")
        self.assertIn("Username=scdc_community;Password=", services["community-service"]["environment"]["ConnectionStrings__Community"])
        self.assertEqual(services["community-service"]["environment"]["ConnectionStrings__CommunityPasswordFile"], "")
        self.assertEqual(services["community-service"]["image"], self.environment["SCDC_COMMUNITY_ROLLBACK_IMAGE"])
        self.assertNotIn("build", services["community-service"])
        web = services["web-client"]["environment"]
        self.assertEqual(web["SCDC_SAMPLE_ENABLED"], "true")
        self.assertEqual(web["SCDC_HEALTH_UPSTREAM"], "sample-service:8080/health")
        self.assertEqual(web["SCDC_COMMUNITY_UPSTREAM"], "community-service:8080")

    def test_stack_env_and_shell_interpolation_preserve_special_characters(self):
        self.env_file.write_text("MESSAGING_DB_PASSWORD=from-stack-file\n")
        services = self.resolve()
        self.assertEqual("from-stack-file", services["postgres"]["environment"]["MESSAGING_DB_PASSWORD"])
        self.environment["MESSAGING_DB_PASSWORD"] = "shell #$ sentinel"
        services = self.resolve()
        # `config` escapes literal dollars for its output to be reusable as Compose input.
        connection = services["postgres"]["environment"]["MESSAGING_DB_PASSWORD"].replace("$$", "$")
        self.assertEqual("shell #$ sentinel", connection)
        runtime = services["chat-service"]["environment"]
        self.assertIn("Database=scdc_messaging;Username=scdc_messaging_service", runtime["ConnectionStrings__Messaging"])
        self.assertNotIn("Password=", runtime["ConnectionStrings__Messaging"])
        self.assertEqual(runtime["ConnectionStrings__MessagingPasswordFile"], "/run/secrets/messaging_database_password")
        self.assertEqual(len(services), 9)

    def test_explicit_environment_override_has_precedence_over_env_files(self):
        override = self.directory / "override.yaml"
        override.write_text("services:\n  identity-service:\n    environment:\n      Modules__Identity__ExposeDevelopmentTokens: 'false'\n")
        services = self.resolve("compose.dev.yaml", override)
        self.assertEqual(services["identity-service"]["environment"]["Modules__Identity__ExposeDevelopmentTokens"], "false")

    def test_enabled_email_still_requires_a_sender(self):
        del self.environment["SCDC_EMAIL_SENDER"]
        with self.assertRaises(subprocess.CalledProcessError):
            self.resolve("ops/compose/compose.email.yaml")


if __name__ == "__main__":
    unittest.main()
